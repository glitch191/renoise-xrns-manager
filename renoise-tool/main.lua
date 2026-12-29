-- Renders songs to WAV on request of the renoise-xrns-manager application.
--
-- The application and this tool exchange two small text files of key=value lines in
-- %LOCALAPPDATA%\renoise-xrns-manager\bridge: request.txt and reply.txt. The last line of a complete
-- file is "end=1". Known requests are hello, render, cancel and finish. Nothing received is executed.
--
-- The application puts a copy of each song in the "output" sub folder, and WAV files are written there too.
-- The songs of the user are never rendered or saved, only the copies. Rendering can leave a song marked as
-- changed, so a copy is saved before the next song is opened. Otherwise Renoise would ask about it each time.

local PROTOCOL = 2
local VERSION = "1.1" -- same as in manifest.xml
local TICK_MS = 500
local REQUEST_MAX_AGE = 30 -- seconds without a sign of the application
local LOAD_TICKS = 60      -- ticks to wait for a song. They stop while Renoise loads or shows a dialog
local SAVE_TICKS = 20      -- ticks to wait until a copy is saved
local QUIET_TICKS = 4      -- ticks without rendering before a render counts as interrupted

local SAMPLE_RATES = { [22050] = true, [44100] = true, [48000] = true, [88200] = true, [96000] = true, [192000] = true }
local BIT_DEPTHS = { [16] = true, [24] = true, [32] = true }
local INTERPOLATIONS = { default = true, precise = true }

local app_data = os.getenv("LOCALAPPDATA")
local bridge = app_data and (app_data .. "\\renoise-xrns-manager\\bridge\\")

local session = nil -- id, original song and current job, only while the application generates
local beat = 0

-- os.clock counts seconds in Renoise.
local function seconds() return os.clock() end

local function read_request()
  local file = io.open(bridge .. "request.txt", "rb")
  if not file then return nil end
  local text = file:read("*a")
  file:close()
  local request = {}
  for key, value in text:gmatch("([%w_]+)=([^\r\n]*)") do request[key] = value end
  if request["end"] ~= "1" then return nil end -- being written
  return request
end

local function write_reply(id, state, job, progress, message)
  beat = beat + 1
  local lines = {
    "protocol=" .. PROTOCOL, "version=" .. VERSION, "renoise=" .. renoise.RENOISE_VERSION,
    "session=" .. id, "beat=" .. beat, "state=" .. state, "job=" .. (job or 0),
    "progress=" .. (progress and ("%.4f"):format(progress) or ""),
    "message=" .. (message or ""):gsub("[\r\n]+", " "), "end=1",
  }
  local file = io.open(bridge .. "reply.txt", "wb")
  if not file then return end -- the application is reading it, the next tick tries again
  file:write(table.concat(lines, "\n"), "\n")
  file:close()
end

local function reply()
  local job = session.job
  write_reply(session.id, job and job.state or session.state, job and job.id, job and job.progress, job and job.message)
end

local function same_path(a, b)
  local function clean(path) return (path:gsub("/", "\\"):gsub("\\+", "\\"):lower()) end
  return clean(a) == clean(b)
end

local function on_new_document()
  if session then session.document_changed = true end
end

local function on_saved_document()
  if session then session.saved = true end
end

local function is_copy(path)
  local folder = bridge .. "output\\"
  return #path > #folder and same_path(path:sub(1, #folder), folder)
end

local function open_session(id)
  session = { id = id, state = "ready", original = renoise.song().file_name }
  renoise.tool().app_new_document_observable:add_notifier(on_new_document)
  renoise.tool().app_saved_document_observable:add_notifier(on_saved_document)
end

local function close_session()
  renoise.tool().app_new_document_observable:remove_notifier(on_new_document)
  renoise.tool().app_saved_document_observable:remove_notifier(on_saved_document)
  session = nil
end

-- Opens the next song once the copy that is open now is saved. Without a path it opens an empty song.
local function step_open()
  local next_song = session.next_song
  if not next_song or not (session.saved or session.load_ticks > SAVE_TICKS) then return end
  session.next_song = nil
  session.document_changed = false
  session.load_ticks = 0
  -- Both return at once, the song is opened later.
  if next_song.path then renoise.app():load_song(next_song.path) else renoise.app():new_song() end
end

local function open_song(path)
  session.next_song = { path = path }
  session.load_ticks = 0
  session.document_changed = false
  session.saved = true
  if is_copy(renoise.song().file_name) then
    session.saved = false
    renoise.app():save_song()
  end
  step_open()
end

-- Jobs

local function is_active(job)
  return job and (job.state == "loading" or job.state == "waiting" or job.state == "rendering")
end

local function set_state(state, message)
  local job = session.job
  job.state, job.message, job.since = state, message, seconds()
  if state ~= "rendering" then job.progress = nil end
end

local function begin_job(request)
  local id = tonumber(request.job)
  if not id or id < 1 or id ~= math.floor(id) then return end
  session.job = {
    id = id,
    song = ("%soutput\\%s-%d.xrns"):format(bridge, session.id, id),
    plugin_delay = math.max(0, math.min(tonumber(request.plugin_delay) or 5, 600)),
    output = ("%soutput\\%s-%d.wav"):format(bridge, session.id, id),
    options = {
      sample_rate = tonumber(request.sample_rate), bit_depth = tonumber(request.bit_depth),
      interpolation = request.interpolation, priority = "high",
    },
  }
  local job = session.job
  if not SAMPLE_RATES[job.options.sample_rate] or not BIT_DEPTHS[job.options.bit_depth] or not INTERPOLATIONS[job.options.interpolation] then
    return set_state("failed", "The render settings are not valid.")
  end
  if not io.exists(job.song) then
    return set_state("failed", "Renoise cannot find the copy of the song.")
  end
  set_state("loading")
  reply() -- Renoise does not answer while it loads
  renoise.app():show_status("renoise-xrns-manager: loading " .. (request.name or "a song"))
  open_song(job.song)
end

local function start_render()
  local job = session.job
  local ok, problem = renoise.song():render(job.options, job.output, function() job.finished = true end)
  if not ok then return set_state("failed", "Renoise refused to render: " .. tostring(problem)) end
  job.quiet_ticks = 0
  set_state("rendering")
  renoise.app():show_status("renoise-xrns-manager: rendering, please wait")
end

local function step_job()
  local job = session.job
  if job.state == "loading" then
    step_open()
    if session.document_changed then
      if job.cancel then set_state("canceled")
      elseif same_path(renoise.song().file_name, job.song) then set_state("waiting")
      else set_state("failed", "Renoise opened another song.") end
    else
      session.load_ticks = session.load_ticks + 1
      if session.load_ticks > LOAD_TICKS then set_state(job.cancel and "canceled" or "failed", "Renoise did not open the song.") end
    end
  elseif job.state == "waiting" then
    if job.cancel then set_state("canceled")
    elseif seconds() - job.since >= job.plugin_delay then start_render() end
  elseif job.state == "rendering" then
    local song = renoise.song()
    if job.finished then return set_state("done") end
    if song.rendering then
      job.progress = song.rendering_progress
      job.quiet_ticks = 0
      if job.cancel and not job.cancel_sent then
        job.cancel_sent = true
        song:cancel_rendering()
      end
    else
      -- There is no callback for a render that was stopped.
      job.quiet_ticks = job.quiet_ticks + 1
      if job.quiet_ticks >= QUIET_TICKS then
        if job.cancel then set_state("canceled")
        else set_state("failed", "The render was stopped in Renoise before its end.") end
      end
    end
  end
end

-- Puts back the song that was open when the generation started. Returns true when nothing is left to do.
local function step_finish()
  if session.state ~= "restoring" then
    session.job = nil
    if not is_copy(renoise.song().file_name) then return true end -- nothing was rendered
    local original = session.original
    if original == "" or is_copy(original) or not io.exists(original) then original = nil end
    session.state = "restoring"
    reply()
    open_song(original)
    return false
  end
  step_open()
  session.load_ticks = session.load_ticks + 1
  return session.document_changed or session.load_ticks > LOAD_TICKS
end

local function tick()
  if not bridge then return end
  local request = read_request()
  local alive = request and math.abs(os.time() - (tonumber(request.time) or 0)) <= REQUEST_MAX_AGE
    and (request.session or ""):match("^[%x%-]+$")

  if not session then
    if not alive or request.command == "finish" then return end
    if tonumber(request.protocol) ~= PROTOCOL then
      write_reply(request.session, "incompatible")
      return
    end
    open_session(request.session)
  elseif alive and request.session ~= session.id and not is_active(session.job) then
    -- The application was restarted. The song to put back stays the same.
    session.id, session.job, session.state = request.session, nil, "ready"
  end

  local mine = alive and request.session == session.id
  local command = mine and request.command or "finish" -- without the application there is nothing more to do
  if session.state == "restoring" then command = "finish" end
  local job = session.job
  if command == "finish" then
    if is_active(job) then job.cancel = true
    elseif step_finish() then
      write_reply(session.id, "finished")
      close_session()
      return
    end
  elseif command == "cancel" and tonumber(request.job) then
    if not job or job.id ~= tonumber(request.job) then
      if not is_active(job) then session.job = { id = tonumber(request.job), state = "canceled" } end
    else job.cancel = true end
  elseif command == "render" and not is_active(job) and (not job or job.id ~= tonumber(request.job)) then
    begin_job(request)
  end
  if is_active(session.job) then step_job() end
  reply()
end

renoise.tool():add_timer(function()
  local ok, problem = pcall(tick)
  if ok or not session then return end
  print("renoise-xrns-manager: " .. tostring(problem))
  if is_active(session.job) then
    session.job.state, session.job.message = "failed", "Error in the Renoise tool: " .. tostring(problem)
  end
end, TICK_MS)

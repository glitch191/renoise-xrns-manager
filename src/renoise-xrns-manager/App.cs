using System.Windows;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Shell;
namespace RenoiseXrnsManager;
public sealed class App(AppPaths paths, AppInstance instance) : Application { public AppPaths P => paths; public AppInstance I => instance; }

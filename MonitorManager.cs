using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;

namespace UpRoot.Services;

/// <summary>
/// Starts / stops the background monitor ("UpRoot.exe --monitor").
/// It is started at logon by a scheduled task with highest privileges (no UAC prompt).
/// </summary>
public static class MonitorManager
{
    public const string TaskName = "UpRoot Monitor";
    public const string RunningMutex = @"Global\UpRoot.Monitor";
    public const string StopEvent = @"Global\UpRoot.MonitorStop";
    public const string Argument = "--monitor";

    public static bool IsRunning
    {
        get
        {
            try
            {
                if (Mutex.TryOpenExisting(RunningMutex, out var m)) { m.Dispose(); return true; }
            }
            catch (UnauthorizedAccessException) { return true; }
            catch { }
            return false;
        }
    }

    /// <summary>Called when the main window starts: keeps the task and the monitor in line with the setting.</summary>
    public static void Sync()
    {
        try
        {
            if (AppSettings.Load().AutoTrack || RootGuard.HasEntries) Enable();
        }
        catch (Exception ex) { Logger.Error("Monitor sync: " + ex.Message); }
    }

    public static void Enable()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        // (Re)create the logon task — the exe path may have changed (update / moved portable copy).
        // Created from XML so it also runs on battery and is never stopped after 72 hours
        // (the defaults of "schtasks /SC ONLOGON" would do both).
        var xmlFile = Path.Combine(Path.GetTempPath(), $"UpRoot-task-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(xmlFile, BuildTaskXml(exe), Encoding.Unicode);
            var (code, output) = PowerShellRunner.RunProgram("schtasks.exe",
                $"/Create /TN \"{TaskName}\" /XML \"{xmlFile}\" /F", 30_000);
            if (code != 0) Logger.Error("schtasks /Create: " + output);
        }
        finally
        {
            try { File.Delete(xmlFile); } catch { }
        }

        if (!IsRunning)
        {
            try { Process.Start(new ProcessStartInfo(exe, Argument) { UseShellExecute = true }); }
            catch (Exception ex) { Logger.Error("Start monitor: " + ex.Message); }
        }
    }

    /// <summary>Task Scheduler definition: at logon of this user, highest privileges, no battery / time limits.</summary>
    public static string BuildTaskXml(string exe)
    {
        var user = SecurityElement.Escape($"{Environment.UserDomainName}\\{Environment.UserName}");
        var cmd = SecurityElement.Escape(exe);
        return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>UpRoot - automatic install tracking</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
      <Delay>PT15S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{cmd}</Command>
      <Arguments>{Argument}</Arguments>
    </Exec>
  </Actions>
</Task>";
    }

    /// <summary>Keeps the monitor in line after a setting or the "cut the root" list changed.</summary>
    public static void Apply()
    {
        if (AppSettings.Load().AutoTrack || RootGuard.HasEntries) Enable();
        else Disable();
    }

    public static void Disable()
    {
        try
        {
            using var ev = new EventWaitHandle(false, EventResetMode.ManualReset, StopEvent);
            ev.Set();
        }
        catch (Exception ex) { Logger.Error("Stop monitor: " + ex.Message); }

        var (code, output) = PowerShellRunner.RunProgram("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F", 30_000);
        if (code != 0 && !output.Contains("cannot find", StringComparison.OrdinalIgnoreCase))
            Logger.Error("schtasks /Delete: " + output);
    }
}

using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace UpRoot.Services;

/// <summary>
/// One main window per Windows session. A second start (or a right-click "Remove with UpRoot") hands its request
/// to the running UpRoot through a named pipe that only administrators may open, and exits.
/// Two UpRoot windows could otherwise run two uninstalls at once (both pausing the guard, both scanning).
/// </summary>
public static class SingleInstance
{
    private const string MutexName = @"Local\UpRoot.MainUI";
    private static string PipeName => $"UpRoot.MainUI.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
    private static Mutex? _mutex;

    public const string Activate = "activate";
    public const string UninstallPath = "uninstall-path";

    /// <summary>True: this process is the main UpRoot of the session.</summary>
    public static bool TryBecomeMain()
    {
        try
        {
            _mutex = new Mutex(true, MutexName, out bool created);
            if (created) return true;
            _mutex.Dispose();
            _mutex = null;
            return false;
        }
        catch (Exception ex)
        {
            Logger.Error("Single instance: " + ex.Message);
            return true;   // can't tell — behave as before (own window)
        }
    }

    /// <summary>Sends "command\targument" to the main UpRoot. False if it doesn't answer.</summary>
    public static bool Send(string command, string argument = "")
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(3000);
            var bytes = Encoding.UTF8.GetBytes(Encode(command, argument) + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Single instance send: " + ex.Message);
            return false;
        }
    }

    /// <summary>The value after "--name" (also "--name=value"), or null.</summary>
    public static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]) ? args[i + 1] : null;
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return args[i][(name.Length + 1)..].Trim('"');
        }
        return null;
    }

    public static string Encode(string command, string argument) =>
        argument == "" ? command : command + "\t" + argument.Replace("\r", "").Replace("\n", "");

    public static (string command, string argument) Decode(string line)
    {
        int tab = line.IndexOf('\t');
        return tab < 0 ? (line.Trim(), "") : (line[..tab].Trim(), line[(tab + 1)..].Trim());
    }

    /// <summary>Receives requests (on a background task; the handler is called on that task).</summary>
    public static void Listen(Action<string, string> onRequest)
    {
        Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var server = CreateServer();
                    await server.WaitForConnectionAsync();
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = await reader.ReadLineAsync();
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        var (cmd, arg) = Decode(line);
                        onRequest(cmd, arg);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error("Single instance listen: " + ex.Message);
                    await Task.Delay(2000);
                }
            }
        });
    }

    private static NamedPipeServerStream CreateServer()
    {
        // Only administrators (UpRoot itself always runs elevated) may send requests
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, security);
    }
}

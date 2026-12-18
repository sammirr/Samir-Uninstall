using System.IO;

namespace SamirUninstaller.Services;

/// <summary>Writes all operations to %ProgramData%\SamirUninstaller\Logs.</summary>
public static class Logger
{
    public static string DataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SamirUninstaller");

    private static readonly string LogDir = Path.Combine(DataRoot, "Logs");
    private static readonly object Lock = new();

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(LogDir);
                var file = Path.Combine(LogDir, $"{DateTime.Now:yyyy-MM-dd}.log");
                File.AppendAllText(file, $"[{DateTime.Now:HH:mm:ss}] {level}: {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

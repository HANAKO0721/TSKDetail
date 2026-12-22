using System.IO;
using System.Text;

namespace TSKDetail.Desktop;

internal static class Diagnostics
{
    private static readonly object Gate = new();
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TSKDetail");
    internal static bool Enabled { get; set; } = true;
    private static readonly string FilePath = Path.Combine(Folder, "runtime.log");

    internal static void Write(string eventName, string detail = "")
    {
        if (!Enabled) return;
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string line = $"{DateTimeOffset.Now:O} {eventName} {detail}{Environment.NewLine}";
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 1024 * 1024)
                    File.WriteAllText(FilePath, line, Encoding.UTF8);
                else
                    File.AppendAllText(FilePath, line, Encoding.UTF8);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"TSKDetail log: {error.Message}");
            }
        }
    }
}

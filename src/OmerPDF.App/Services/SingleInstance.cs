using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace OmerPDF.App.Services;

/// <summary>
/// Single-instance support: the first process owns a named mutex and listens on a named pipe.
/// Later processes (e.g. double-clicking another PDF in Explorer) forward their file paths to it and exit,
/// so the file opens as a new tab in the existing window.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    // Must be identical in every process: string.GetHashCode() is randomised per process in .NET, so use SHA-256.
    private static readonly string Id = "OmerPDF-" + Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName
            // a portable copy is its own app: it must not hand files to an installed copy (or another stick)
            + (Core.AppPaths.IsPortable ? "|" + AppContext.BaseDirectory.ToLowerInvariant() : ""))))[..16];
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();
    public bool IsFirstInstance { get; }

    public event Action<string[]>? FilesReceived;

    public SingleInstance()
    {
        _mutex = new Mutex(true, "Local\\" + Id, out bool created);
        IsFirstInstance = created;
    }

    /// <summary>Sends arguments to the running instance. Returns true on success.</summary>
    public static bool SendToFirstInstance(string[] args)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", Id, PipeDirection.Out);
                client.Connect(1000);
                using var w = new StreamWriter(client, Encoding.UTF8);
                w.Write(string.Join("\n", args.Length == 0 ? new[] { "--activate" } : args));
                w.Flush();
                return true;
            }
            catch { Thread.Sleep(300); }
        }
        return false;
    }

    public void StartListening()
    {
        var thread = new Thread(() =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Id, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    server.WaitForConnectionAsync(_cts.Token).GetAwaiter().GetResult();
                    using var r = new StreamReader(server, Encoding.UTF8);
                    var text = r.ReadToEnd();
                    var files = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    FilesReceived?.Invoke(files);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { OmerPDF.Core.Log.Error("Single-instance pipe", ex); Thread.Sleep(200); }
            }
        }) { IsBackground = true, Name = "OmerPDF SingleInstance" };
        thread.Start();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _mutex.ReleaseMutex(); } catch { }
        _mutex.Dispose();
    }
}

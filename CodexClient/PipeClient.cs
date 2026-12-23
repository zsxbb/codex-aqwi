using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CodexClient;

internal sealed class PipeClient : IDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private StreamWriter _writer;
    private readonly object _writeLock = new();

    public event Action<bool> ConnectionChanged;
    public event Action<Dictionary<string, string>> StateReceived;

    public bool IsConnected { get; private set; }

    public PipeClient(string pipeName)
    {
        _pipeName = pipeName;
    }

    public void Start()
    {
        Task.Run(ConnectLoop, _cts.Token);
    }

    private async Task ConnectLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(1500, _cts.Token);

                SetConnected(true);
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };

                lock (_writeLock) { _writer = writer; }
                Send("getState");

                while (!_cts.IsCancellationRequested && pipe.IsConnected)
                {
                    string line = await reader.ReadLineAsync();
                    if (line == null) break;
                    if (line.StartsWith("state\t"))
                    {
                        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        string[] parts = line.Split('\t');
                        for (int i = 1; i < parts.Length; i++)
                        {
                            int eq = parts[i].IndexOf('=');
                            if (eq > 0)
                                dict[parts[i][..eq]] = parts[i][(eq + 1)..];
                        }
                        StateReceived?.Invoke(dict);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Game still loading pipe server; retry
            }
            finally
            {
                lock (_writeLock) { _writer = null; }
                SetConnected(false);
            }

            try { await Task.Delay(500, _cts.Token); } catch { break; }
        }
    }

    private void SetConnected(bool connected)
    {
        if (IsConnected == connected) return;
        IsConnected = connected;
        ConnectionChanged?.Invoke(connected);
    }

    public void Send(string cmd, string key = "", string value = "")
    {
        lock (_writeLock)
        {
            if (_writer == null) return;
            try
            {
                string line = string.IsNullOrEmpty(key) ? cmd
                    : string.IsNullOrEmpty(value) ? $"{cmd}\t{key}"
                    : $"{cmd}\t{key}\t{value}";
                _writer.WriteLine(line);
            }
            catch
            {
                _writer = null;
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}

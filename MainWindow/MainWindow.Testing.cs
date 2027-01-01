#if DEBUG
using FluentBrowser.Pages;
using Microsoft.UI.Xaml.Controls;

using System;
using System.Buffers.Binary;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private const int MaxTestMessageBytes = 64 * 1024;

    private static readonly UTF8Encoding TestPipeUtf8 =
        new(false, true);

    private static readonly object TestServerLogLock = new();

    private readonly List<TabViewItem> _testSettingsTabs = [];

    private TabViewItem? _testOriginalSelectedTab;

    private CancellationTokenSource? _testCommandServerCancellation;
    private Task? _testCommandServerTask;
    private NamedPipeServerStream? _activeTestPipe;

    internal void StartTestCommandServer()
    {
        if (_testCommandServerTask is not null)
            return;

        string pipeName = $"FluentBrowser.Tests.{Environment.ProcessId}";

        _testCommandServerCancellation =
            new CancellationTokenSource();

        TestServerLog($"starting server PID: {Environment.ProcessId}");

        _testCommandServerTask = RunTestCommandServerAsync(
            pipeName,
            _testCommandServerCancellation.Token);
    }

    internal void StopTestCommandServer()
    {
        TestServerLog("stopping server");

        _testCommandServerCancellation?.Cancel();

        Volatile.Read(ref _activeTestPipe)?.Dispose();
    }

    private async Task RunTestCommandServerAsync(
        string pipeName,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;

            try
            {
                pipe = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous |
                    PipeOptions.CurrentUserOnly);

                Volatile.Write(ref _activeTestPipe, pipe);

                TestServerLog($"listening on {pipeName}");

                await pipe.WaitForConnectionAsync(cancellationToken);

                TestServerLog("client connected");

                string command = await ReadTestMessageAsync(
                    pipe,
                    cancellationToken);

                TestServerLog($"received: {command}");

                string response;

                try
                {
                    response =
                        await ExecuteTestCommandOnUIThreadAsync(command);
                }
                catch (Exception ex)
                {
                    TestServerLog($"command failed: {ex}");

                    response =
                        $"ERROR|{ex.GetType().Name}|" +
                        Convert.ToBase64String(
                            Encoding.UTF8.GetBytes(ex.ToString()));
                }

                await WriteTestMessageAsync(
                    pipe,
                    response,
                    cancellationToken);

                TestServerLog($"response sent: {response}");
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
                when (cancellationToken.IsCancellationRequested)
            {
                TestServerLog($"server stopped during io: {ex.Message}");
                break;
            }
            catch (Exception ex)
            {
                TestServerLog($"server error: {ex}");

                await Task.Delay(250);
            }
            finally
            {
                if (ReferenceEquals(
                    Volatile.Read(ref _activeTestPipe),
                    pipe))
                {
                    Volatile.Write(ref _activeTestPipe, null);
                }

                pipe?.Dispose();
            }
        }

        TestServerLog("server stopped");
    }

    private Task<string> ExecuteTestCommandOnUIThreadAsync(
        string command)
    {
        var completion = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        bool enqueued = DispatcherQueue.TryEnqueue(() =>
        {
            _ = CompleteTestCommandAsync(command, completion);
        });

        if (!enqueued)
        {
            completion.TrySetException(
                new InvalidOperationException(
                    "could not dispatch the test command to the ui thread"));
        }

        return completion.Task;
    }

    private async Task CompleteTestCommandAsync(
        string command,
        TaskCompletionSource<string> completion)
    {
        try
        {
            string response = await ExecuteTestCommandAsync(command);
            completion.TrySetResult(response);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private async Task<string> ExecuteTestCommandAsync(string command)
    {
        string[] parts = command.Split('|');

        switch (parts[0])
        {
            case "OPEN_PDF_VIEWER":
                AddNewTab(CreateNewTab(new Uri(@"C:\Users\nooby\OneDrive\Documents\sample-local-pdf.pdf").AbsoluteUri), true); // :flushed:
                return "OK";

            case "OPEN_SETTINGS_TABS":
                {
                    if (parts.Length != 2 ||
                        !int.TryParse(parts[1], out int count))
                    {
                        throw new InvalidDataException();
                    }

                    int opened =
                        await OpenSettingsTabsForTestingAsync(count);

                    return $"OK|{opened}";
                }

            case "CLOSE_SETTINGS_TABS":
                {
                    if (parts.Length != 1)
                    {
                        throw new InvalidDataException();
                    }

                    int closed =
                        await CloseSettingsTabsForTestingAsync();

                    return $"OK|{closed}";
                }

            case "GET_MANAGED_HEAP":
                {
                    long heapBytes = GC.GetTotalMemory(false);
                    return $"OK|{heapBytes}";
                }

            case "COLLECT_GARBAGE":
                await Task.Run(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                });
                TestServerLog(
                    $"settings pages alive: {SettingsPage.Instances.Count(p => p.IsAlive)}");
                return "OK|0";

            default:
                throw new InvalidOperationException();
        }
    }

    private async Task<int> OpenSettingsTabsForTestingAsync(int count)
    {
        if (count is < 1 or > 50)
            throw new ArgumentOutOfRangeException(nameof(count));

        if (_testSettingsTabs.Count != 0)
        {
            throw new InvalidOperationException("test settings tabs already open");
        }

        _testOriginalSelectedTab =
            MainTabView.SelectedItem as TabViewItem;

        try
        {
            for (int i = 0; i < count; i++)
            {
                TabViewItem tab =
                    await ShowPageAsync(typeof(SettingsPage));

                _testSettingsTabs.Add(tab);

                TestServerLog($"created settings tab {i + 1}/{count}");
            }

            return _testSettingsTabs.Count;
        }
        catch
        {
            await CloseSettingsTabsForTestingAsync();
            throw;
        }
    }

    private async Task<int> CloseSettingsTabsForTestingAsync()
    {
        int closed = 0;

        for (int i = _testSettingsTabs.Count - 1; i >= 0; i--)
        {
            TabViewItem tab = _testSettingsTabs[i];

            if (!MainTabView.TabItems.Contains(tab))
                continue;

            await CloseTabAsync(tab);

            if (MainTabView.TabItems.Contains(tab))
            {
                throw new InvalidOperationException(
                    "a test-created settings tab failed to close");
            }

            closed++;
        }

        _testSettingsTabs.Clear();

        if (_testOriginalSelectedTab is TabViewItem originalTab &&
            MainTabView.TabItems.Contains(originalTab))
        {
            MainTabView.SelectedItem = originalTab;
        }

        _testOriginalSelectedTab = null;

        return closed;
    }

    private static async Task<string> ReadTestMessageAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        byte[] header = new byte[4];

        await stream.ReadExactlyAsync(
            header.AsMemory(),
            cancellationToken);

        int length = BinaryPrimitives.ReadInt32LittleEndian(header);

        if (length < 0 || length > MaxTestMessageBytes)
        {
            throw new InvalidDataException($"invalid test message length: {length}");
        }

        byte[] payload = new byte[length];

        await stream.ReadExactlyAsync(
            payload.AsMemory(),
            cancellationToken);

        return TestPipeUtf8.GetString(payload);
    }

    private static async Task WriteTestMessageAsync(
        Stream stream,
        string message,
        CancellationToken cancellationToken)
    {
        byte[] payload = TestPipeUtf8.GetBytes(message);

        if (payload.Length > MaxTestMessageBytes)
        {
            throw new InvalidDataException("test message exceeds the maximum allowed size");
        }

        byte[] header = new byte[4];

        BinaryPrimitives.WriteInt32LittleEndian(
            header,
            payload.Length);

        await stream.WriteAsync(header.AsMemory(), cancellationToken);
        await stream.WriteAsync(payload.AsMemory(), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static void TestServerLog(string message)
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"FluentBrowser.Tests.{Environment.ProcessId}.log");

        string entry =
            $"[{DateTime.Now:HH:mm:ss.fff}] {message}";

        System.Diagnostics.Debug.WriteLine($"[TestServer] {entry}");

        try
        {
            lock (TestServerLogLock)
            {
                File.AppendAllText(
                    path,
                    entry + Environment.NewLine);
            }
        }
        catch (IOException ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"could not write log: {ex}");
        }
    }
}
#endif
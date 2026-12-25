#if DEBUG
using FluentBrowser.Pages;
using Microsoft.UI.Xaml.Controls;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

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

        string pipeName =
            $"FluentBrowser.Tests.{Environment.ProcessId}";

        _testCommandServerCancellation =
            new CancellationTokenSource();

        TestServerLog($"Starting server. PID: {Environment.ProcessId}");

        _testCommandServerTask = RunTestCommandServerAsync(
            pipeName,
            _testCommandServerCancellation.Token);
    }

    internal void StopTestCommandServer()
    {
        TestServerLog("Stopping server.");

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

                TestServerLog($"Listening on {pipeName}.");

                await pipe.WaitForConnectionAsync(cancellationToken);

                TestServerLog("Client connected.");

                string command = await ReadTestMessageAsync(
                    pipe,
                    cancellationToken);

                TestServerLog($"Received: {command}");

                string response;

                try
                {
                    response =
                        await ExecuteTestCommandOnUIThreadAsync(command);
                }
                catch (Exception ex)
                {
                    TestServerLog($"Command failed: {ex}");

                    response =
                        $"ERROR|{ex.GetType().Name}|" +
                        Convert.ToBase64String(
                            Encoding.UTF8.GetBytes(ex.ToString()));
                }

                await WriteTestMessageAsync(
                    pipe,
                    response,
                    cancellationToken);

                TestServerLog($"Response sent: {response}");
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
                when (cancellationToken.IsCancellationRequested)
            {
                TestServerLog($"Server stopped during I/O: {ex.Message}");
                break;
            }
            catch (Exception ex)
            {
                TestServerLog($"Server error: {ex}");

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

        TestServerLog("Server stopped.");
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
                    "Could not dispatch the test command to the UI thread."));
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
            case "OPEN_SETTINGS_TABS":
                {
                    if (parts.Length != 2 ||
                        !int.TryParse(parts[1], out int count))
                    {
                        throw new InvalidDataException(
                            "Invalid OPEN_SETTINGS_TABS command.");
                    }

                    int opened =
                        await OpenSettingsTabsForTestingAsync(count);

                    return $"OK|{opened}";
                }

            case "CLOSE_SETTINGS_TABS":
                {
                    if (parts.Length != 1)
                    {
                        throw new InvalidDataException(
                            "Invalid CLOSE_SETTINGS_TABS command.");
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

            case "GC_COLLECT":
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();

                    long heapBytes = GC.GetTotalMemory(true);
                    return $"OK|{heapBytes}";
                }

            default:
                throw new InvalidOperationException(
                    "Unknown test command.");
        }
    }

    private async Task<int> OpenSettingsTabsForTestingAsync(int count)
    {
        if (count is < 1 or > 50)
            throw new ArgumentOutOfRangeException(nameof(count));

        if (_testSettingsTabs.Count != 0)
        {
            throw new InvalidOperationException(
                "Test Settings tabs are already open.");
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

                TestServerLog($"Created Settings tab {i + 1}/{count}.");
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
                    "A test-created Settings tab failed to close.");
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
            throw new InvalidDataException(
                $"Invalid test message length: {length}.");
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
            throw new InvalidDataException(
                "Test message exceeds the maximum allowed size.");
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
                $"[TestServer] Could not write log: {ex}");
        }
    }
}
#endif
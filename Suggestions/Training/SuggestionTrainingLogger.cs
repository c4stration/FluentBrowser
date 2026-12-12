using FluentBrowser.Shared;
using MessagePack;
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FluentBrowser;

public static class SuggestionTrainingLogger
{
    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly ConcurrentQueue<SuggestionImpression> _impressions = new();
    private static readonly ConcurrentQueue<SuggestionClick> _clicks = new();
    private static int _flushScheduled;

    private static string GetPath(string fileName) =>
        Paths.SuggestionsFile(fileName);

    public static Task LogImpressionAsync(SuggestionImpression impression)
    {
        _impressions.Enqueue(impression);
        ScheduleFlush();
        return Task.CompletedTask;
    }

    public static Task LogClickAsync(SuggestionClick click)
    {
        _clicks.Enqueue(click);
        ScheduleFlush();
        return Task.CompletedTask;
    }

    private static void ScheduleFlush()
    {
        if (Interlocked.Exchange(ref _flushScheduled, 1) != 0)
            return;

        _ = Task.Run(async () =>
        {
            // Coalesce a burst of rendered rows into one disk operation.
            await Task.Delay(500);

            await LogSafelyAsync("batched telemetry", FlushQueuedAsync);

            Volatile.Write(ref _flushScheduled, 0);

            if (!_impressions.IsEmpty || !_clicks.IsEmpty)
                ScheduleFlush();
        });
    }

    private static async Task FlushQueuedAsync()
    {
        var impressions = new List<SuggestionImpression>();
        var clicks = new List<SuggestionClick>();

        while (_impressions.TryDequeue(out SuggestionImpression? impression))
            impressions.Add(impression);

        while (_clicks.TryDequeue(out SuggestionClick? click))
            clicks.Add(click);

        if (impressions.Count > 0)
        {
            await AppendAsync(
                "SuggestionImpressions.msgpack",
                "SuggestionImpressions.jsonl",
                impressions);
        }

        if (clicks.Count > 0)
        {
            await AppendAsync(
                "SuggestionClicks.msgpack",
                "SuggestionClicks.jsonl",
                clicks);
        }
    }

    private static async Task LogSafelyAsync(
        string operation,
        Func<Task> write)
    {
        try
        {
            await Task.Run(write);
        }
        catch (Exception exception)
        {
            // Telemetry must never bring down address-bar interaction. Existing
            // log files can be from older formats, so retain the diagnostics.
            Debug.WriteLine(
                $"[Autocomplete] {operation} logging failed: {exception}");
        }
    }

    public static async Task EnsureMessagePackLogsAsync()
    {
        await _lock.WaitAsync();

        try
        {
            await MigrateJsonLinesAsync<SuggestionImpression>(
                "SuggestionImpressions.jsonl",
                "SuggestionImpressions.msgpack");

            await MigrateJsonLinesAsync<SuggestionClick>(
                "SuggestionClicks.jsonl",
                "SuggestionClicks.msgpack");

            string impressionsPath = GetPath("SuggestionImpressions.msgpack");
            string clicksPath = GetPath("SuggestionClicks.msgpack");

            await EnsureFramedAsync<SuggestionImpression>(impressionsPath);
            await EnsureFramedAsync<SuggestionClick>(clicksPath);

            await CompactIfNeededAsync<SuggestionImpression>(impressionsPath);
            await CompactIfNeededAsync<SuggestionClick>(clicksPath);
        }
        finally
        {
            _lock.Release();
        }
    }

    private static async Task AppendAsync<T>(
        string fileName,
        string legacyFileName,
        IReadOnlyList<T> values)
    {
        var timer = Stopwatch.StartNew();
        await _lock.WaitAsync();

        try
        {
            await MigrateJsonLinesAsync<T>(
                legacyFileName,
                fileName);

            string path = GetPath(fileName);

            await EnsureFramedAsync<T>(path);
            await CompactIfNeededAsync<T>(path);

            await using (var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read,
                4096,
                useAsync: true))
            {
                if (stream.Length == 0)
                    await SuggestionTrainingLogFormat.WriteHeaderAsync(stream);

                foreach (T value in values)
                {
                    byte[] data = MessagePackSerializer.Serialize(
                        value,
                        MessagePackData.Options);

                    await SuggestionTrainingLogFormat.WriteRecordAsync(
                        stream,
                        data);
                }
            }

            await CompactIfNeededAsync<T>(path);
        }
        finally
        {
            _lock.Release();
            Debug.WriteLine($"[Autocomplete] impression/click logging: {timer.ElapsedMilliseconds} ms");
        }
    }

    private static async Task EnsureFramedAsync<T>(string path)
    {
        if (!File.Exists(path))
            return;

        byte[] data = await File.ReadAllBytesAsync(path);

        if (SuggestionTrainingLogFormat.HasHeader(data))
        {
            _ = SuggestionTrainingLogFormat.Deserialize<T>(
                data,
                out int validLength);

            if (validLength < data.Length)
            {
                await using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    useAsync: true);

                stream.SetLength(validLength);
                await stream.FlushAsync();
            }

            return;
        }

        List<T> records = SuggestionTrainingLogFormat.Deserialize<T>(data);

        await RewriteFramedAsync(path, records);
    }

    private static async Task RewriteFramedAsync<T>(
        string path,
        IEnumerable<T> records)
    {
        string temporaryPath = path + ".tmp";

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                useAsync: true))
            {
                await SuggestionTrainingLogFormat.WriteHeaderAsync(stream);

                foreach (T record in records)
                {
                    byte[] data = MessagePackSerializer.Serialize(
                        record,
                        MessagePackData.Options);

                    await SuggestionTrainingLogFormat.WriteRecordAsync(
                        stream,
                        data);
                }

                await stream.FlushAsync();
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);

            throw;
        }
    }

    private static async Task CompactIfNeededAsync<T>(string path)
    {
        if (!File.Exists(path) ||
            new FileInfo(path).Length <=
                SuggestionTrainingLogFormat.MaximumFileSizeBytes)
        {
            return;
        }

        byte[] data = await File.ReadAllBytesAsync(path);
        List<T> records = SuggestionTrainingLogFormat.Deserialize<T>(data);

        var retainedRecords = new List<byte[]>();
        long retainedSize = SuggestionTrainingLogFormat.HeaderLength;

        for (int i = records.Count - 1; i >= 0; i--)
        {
            byte[] recordData = MessagePackSerializer.Serialize(
                records[i],
                MessagePackData.Options);

            long recordSize =
                SuggestionTrainingLogFormat.LengthPrefixSize +
                recordData.Length;

            if (retainedRecords.Count > 0 &&
                retainedSize + recordSize >
                    SuggestionTrainingLogFormat.CompactedFileSizeBytes)
            {
                break;
            }

            retainedRecords.Add(recordData);
            retainedSize += recordSize;

            if (retainedSize >=
                SuggestionTrainingLogFormat.CompactedFileSizeBytes)
            {
                break;
            }
        }

        retainedRecords.Reverse();

        string temporaryPath = path + ".tmp";

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                useAsync: true))
            {
                await SuggestionTrainingLogFormat.WriteHeaderAsync(stream);

                foreach (byte[] recordData in retainedRecords)
                {
                    await SuggestionTrainingLogFormat.WriteRecordAsync(
                        stream,
                        recordData);
                }

                await stream.FlushAsync();
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);

            throw;
        }
    }

    private static async Task MigrateJsonLinesAsync<T>(
        string legacyFileName,
        string fileName)
    {
        string legacyPath = GetPath(legacyFileName);
        string path = GetPath(fileName);

        if (!File.Exists(legacyPath))
            return;

        if (File.Exists(path))
        {
            File.Delete(legacyPath);
            return;
        }

        string temporaryPath = path + ".tmp";

        try
        {
            string[] lines = await File.ReadAllLinesAsync(legacyPath);

            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                useAsync: true))
            {
                await SuggestionTrainingLogFormat.WriteHeaderAsync(stream);

                foreach (string line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    T? value = JsonSerializer.Deserialize<T>(line);

                    if (value is null)
                        continue;

                    byte[] data = MessagePackSerializer.Serialize(
                        value,
                        MessagePackData.Options);

                    await SuggestionTrainingLogFormat.WriteRecordAsync(
                        stream,
                        data);
                }

                await stream.FlushAsync();
            }

            File.Move(temporaryPath, path);
            File.Delete(legacyPath);
        }
        catch
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);

            throw;
        }
    }
}

internal static class SuggestionTrainingLogFormat
{
    private static readonly byte[] HeaderBytes =
        System.Text.Encoding.ASCII.GetBytes("FBLG0001");

    public const int HeaderLength = 8;
    public const int LengthPrefixSize = sizeof(int);
    public const int MaximumRecordLength = 16 * 1024 * 1024;
    public const long MaximumFileSizeBytes = 10 * 1024 * 1024;
    public const long CompactedFileSizeBytes = 8 * 1024 * 1024;

    public static bool HasHeader(byte[] data) =>
        data.Length >= HeaderLength &&
        data.AsSpan(0, HeaderLength).SequenceEqual(HeaderBytes);

    public static async Task WriteHeaderAsync(Stream stream)
    {
        await stream.WriteAsync(HeaderBytes);
    }

    public static async Task WriteRecordAsync(
        Stream stream,
        byte[] data)
    {
        if (data.Length == 0 || data.Length > MaximumRecordLength)
        {
            throw new InvalidDataException(
                $"Invalid suggestion training record size: {data.Length} bytes.");
        }

        byte[] lengthPrefix = new byte[LengthPrefixSize];

        BinaryPrimitives.WriteInt32LittleEndian(
            lengthPrefix,
            data.Length);

        await stream.WriteAsync(lengthPrefix);
        await stream.WriteAsync(data);
    }

    public static List<T> Deserialize<T>(byte[] data) =>
        Deserialize<T>(data, out _);

    public static List<T> Deserialize<T>(
        byte[] data,
        out int validLength)
    {
        var result = new List<T>();

        if (!HasHeader(data))
        {
            validLength = data.Length;
            DeserializeLegacy(data, result);
            return result;
        }

        int offset = HeaderLength;
        validLength = HeaderLength;

        while (offset < data.Length)
        {
            if (data.Length - offset < LengthPrefixSize)
                break;

            int length = BinaryPrimitives.ReadInt32LittleEndian(
                data.AsSpan(offset, LengthPrefixSize));

            int recordOffset = offset + LengthPrefixSize;

            if (length <= 0 ||
                length > MaximumRecordLength ||
                length > data.Length - recordOffset)
            {
                break;
            }

            try
            {
                var reader = new MessagePackReader(
                    new ReadOnlySequence<byte>(
                        data.AsMemory(recordOffset, length)));

                T? value = MessagePackSerializer.Deserialize<T>(
                    ref reader,
                    MessagePackData.Options);

                if (!reader.End)
                    break;

                if (value is not null)
                    result.Add(value);
            }
            catch (Exception)
            {
                break;
            }

            offset = recordOffset + length;
            validLength = offset;
        }

        return result;
    }

    private static void DeserializeLegacy<T>(
        byte[] data,
        List<T> result)
    {
        var reader = new MessagePackReader(
            new ReadOnlySequence<byte>(data.AsMemory()));

        while (!reader.End)
        {
            try
            {
                T? value = MessagePackSerializer.Deserialize<T>(
                    ref reader,
                    MessagePackData.Options);

                if (value is not null)
                    result.Add(value);
            }
            catch (Exception)
            {
                break;
            }
        }
    }
}

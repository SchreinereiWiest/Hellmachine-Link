using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Hellmachine.Link.Core.Monitoring;

namespace Hellmachine.Link.Windows.Monitoring;

public static class NvidiaSmi
{
    public static async Task<IReadOnlyList<GpuSample>?> ReadAsync(CancellationToken token)
    {
        string[] paths = [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
        ];
        var path = paths.FirstOrDefault(candidate => Path.IsPathFullyQualified(candidate) && File.Exists(candidate));
        if (path is null) { return null; }

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(path)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(path)!,
                ArgumentList =
                {
                    "--query-gpu=name,uuid,utilization.gpu,memory.used,memory.total,power.draw,temperature.gpu,fan.speed",
                    "--format=csv,noheader,nounits",
                },
            },
        };

        token.ThrowIfCancellationRequested();
        if (!process.Start()) { return null; }
        try
        {
            var output = ReadBoundedAsync(process.StandardOutput, token);
            var errors = ReadBoundedAsync(process.StandardError, token);
            await Task.WhenAll(process.WaitForExitAsync(token), output, errors).ConfigureAwait(false);
            return process.ExitCode == 0 ? Parse(await output.ConfigureAwait(false)) : null;
        }
        finally
        {
            try
            {
                if (!process.HasExited) { process.Kill(entireProcessTree: true); }
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { }
        }
    }

    public static IReadOnlyList<GpuSample> Parse(string output)
    {
        List<GpuSample> result = [];
        foreach (var line in output.Split('\n'))
        {
            var fields = Split(line);
            if (fields.Count != 8 || string.IsNullOrWhiteSpace(fields[0])) { continue; }
            result.Add(new(SafeLabel(fields[0], 64), fields[1].StartsWith("GPU-", StringComparison.Ordinal) ? SafeLabel(fields[1], 48) : null,
                Number(fields[2], 0, 100), Bytes(fields[3]), Bytes(fields[4]), Number(fields[5], 0, 5000),
                Number(fields[6], -40, 200), Number(fields[7], 0, 100)));
            if (result.Count == 6) { break; }
        }

        return result;
    }

    private static List<string> Split(string line)
    {
        var cells = new List<string>();
        var quoted = false;
        var cell = new System.Text.StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            var character = line[i];
            if (character == '"' && quoted && i + 1 < line.Length && line[i + 1] == '"')
            {
                cell.Append('"');
                i++;
            }
            else if (character == '"') { quoted = !quoted; }
            else if (character == ',' && !quoted)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else { cell.Append(character); }
        }
        if (!quoted) { cells.Add(cell.ToString().Trim()); }
        return cells;
    }

    private static double? Number(string value, double minimum, double maximum) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
        double.IsFinite(number) && number >= minimum && number <= maximum ? number : null;

    private static long? Bytes(string value) => Number(value, 0, 1048576) is { } mib ? (long)(mib * 1024 * 1024) : null;
    private static string SafeLabel(string label, int limit) => new(label.Where(c => !char.IsControl(c)).Take(limit).ToArray());

    private static async Task<string> ReadBoundedAsync(StreamReader stream, CancellationToken token)
    {
        const int Limit = 8192;
        var buffer = new char[Limit + 1];
        var read = await stream.ReadBlockAsync(buffer, token).ConfigureAwait(false);
        if (read > Limit) { throw new InvalidDataException("Sensor output exceeds its limit."); }
        return new(buffer, 0, read);
    }
}

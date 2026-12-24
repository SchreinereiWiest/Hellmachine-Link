using System.Text.Json;
using System.Text;

namespace Hellmachine.Link.Core.Settings;

public sealed class JsonSettingsStore<T>
    where T : class
{
    private const int MaxBytes = 64 * 1024;
    private static readonly JsonSerializerOptions WriteOptions = new(LinkJson.Options) { WriteIndented = true };

    private readonly string path;
    private readonly T defaults;
    private readonly Func<T, bool> isValid;
    private readonly Func<JsonElement, T> migrateV0;

    internal JsonSettingsStore(string path, T defaults, Func<T, bool> isValid, Func<JsonElement, T> migrateV0)
    {
        this.path = path;
        this.defaults = defaults;
        this.isValid = isValid;
        this.migrateV0 = migrateV0;
    }

    public async Task<SettingsResult<T>> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await AtomicFile.ReadAsync(path, MaxBytes, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(WithoutBom(bytes), LinkJson.DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schemaVersion", out var schemaVersion) ||
                schemaVersion.ValueKind != JsonValueKind.Number ||
                !schemaVersion.TryGetInt32(out var version))
            {
                return new(defaults, SettingsState.Invalid);
            }

            return version switch
            {
                SettingsSchema.Current => Validate(root.Deserialize<T>(LinkJson.Options), SettingsState.Loaded),
                0 => Validate(migrateV0(root), SettingsState.Migrated),
                _ => new(defaults, SettingsState.UnsupportedVersion),
            };
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(defaults, SettingsState.Defaults);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            return new(defaults, SettingsState.Invalid);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new(defaults, SettingsState.Unreadable);
        }
    }

    public async Task<bool> TrySaveAsync(T value, CancellationToken cancellationToken)
    {
        if (!isValid(value) || !(await LoadAsync(cancellationToken).ConfigureAwait(false)).CanSave)
        {
            return false;
        }

        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, WriteOptions);
            if (bytes.Length > MaxBytes)
            {
                return false;
            }

            await AtomicFile.WriteAsync(path, bytes, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private SettingsResult<T> Validate(T? value, SettingsState state) =>
        value is not null && isValid(value) ? new(value, state) : new(defaults, SettingsState.Invalid);

    private static ReadOnlyMemory<byte> WithoutBom(byte[] bytes) =>
        bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsMemory(Encoding.UTF8.Preamble.Length) : bytes;
}

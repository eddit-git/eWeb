using System.Collections.Concurrent;
using Dapper;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Storage;

/// <summary>Settings of one profile. Reads come from memory; changes are stored in the background in order.</summary>
public sealed class SettingsService : ISettingsService
{
    private readonly ConcurrentDictionary<string, object> _values = new();
    private readonly ProfileDatabase _database;
    private readonly ILogger<SettingsService> _logger;
    private readonly Lock _pendingLock = new();
    private Task _pending = Task.CompletedTask;

    public SettingsService(ProfileDatabase database, ILogger<SettingsService> logger)
    {
        _database = database;
        _logger = logger;
        foreach (var (key, json) in database.ReadAsync(c => c.Query<(string, string)>("SELECT Key, Value FROM ApplicationSettings").ToList()).GetAwaiter().GetResult())
            if (BrowserSettings.Find(key) is { } setting && SettingJson.Read(setting, json) is { } value) _values[key] = value;
    }

    public event Action<SettingDefinition>? Changed;

    public T Get<T>(Setting<T> setting) where T : notnull => (T)GetValue(setting);

    public object GetValue(SettingDefinition setting) => _values.GetValueOrDefault(setting.Key, setting.DefaultValue);

    public bool IsModified(SettingDefinition setting) => _values.ContainsKey(setting.Key);

    public void SetValue(SettingDefinition setting, object value)
    {
        var normalized = setting.Normalize(value) ?? throw new ArgumentException($"'{value}' is not valid for {setting.Key}.", nameof(value));
        if (normalized.Equals(GetValue(setting))) return;
        if (normalized.Equals(setting.DefaultValue)) { Reset(setting); return; }

        _values[setting.Key] = normalized;
        var json = SettingJson.Write(setting, normalized);
        Store("INSERT INTO ApplicationSettings VALUES (@Key, @json) ON CONFLICT (Key) DO UPDATE SET Value = @json", new { setting.Key, json });
        Changed?.Invoke(setting);
    }

    public void Reset(SettingDefinition setting)
    {
        if (!_values.TryRemove(setting.Key, out _)) return;
        Store("DELETE FROM ApplicationSettings WHERE Key = @Key", new { setting.Key });
        Changed?.Invoke(setting);
    }

    public Task FlushAsync()
    {
        lock (_pendingLock) return _pending;
    }

    private void Store(string sql, object parameters)
    {
        lock (_pendingLock) _pending = StoreAfterAsync(_pending);

        async Task StoreAfterAsync(Task previous)
        {
            await previous.ConfigureAwait(false);
            try { await _database.WriteAsync(c => { c.Execute(sql, parameters); }).ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogError(ex, "A setting could not be saved"); }
        }
    }
}

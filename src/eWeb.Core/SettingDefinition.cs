namespace eWeb.Core;

public enum SettingLevel { Basic, Advanced, Expert }

public sealed record SettingChoice(object Value, string Label)
{
    // Read aloud by screen readers.
    public override string ToString() => Label;
}

/// <summary>Describes one setting completely, so the settings page, search, reset and export need no per-setting code.</summary>
public abstract record SettingDefinition(string Key, string Category, string Title, string Description)
{
    public SettingLevel Level { get; init; }
    public bool RequiresRestart { get; init; }

    /// <summary>Extra words that should find this setting in search.</summary>
    public string Keywords { get; init; } = "";

    /// <summary>Managed by a page of its own, because the value is more than one line of text.</summary>
    public bool IsStructured { get; init; }

    /// <summary>The text is the path of a folder.</summary>
    public bool IsFolder { get; init; }

    /// <summary>What the user has to agree to before a switch is turned on.</summary>
    public string Warning { get; init; } = "";

    public IReadOnlyList<SettingChoice> Choices { get; init; } = [];
    public double Minimum { get; init; }
    public double Maximum { get; init; } = 100;
    public double Step { get; init; } = 1;

    public abstract Type ValueType { get; }
    public abstract object DefaultValue { get; }

    /// <summary>Brings a stored or imported value into the allowed range. Returns null if it cannot be used.</summary>
    public abstract object? Normalize(object? value);
}

public sealed record Setting<T>(string Key, string Category, string Title, string Description, T Default)
    : SettingDefinition(Key, Category, Title, Description) where T : notnull
{
    /// <summary>An additional check for free text, returning whether the value is acceptable.</summary>
    public Func<T, bool>? IsValid { get; init; }

    public override Type ValueType => typeof(T);
    public override object DefaultValue => Default;

    public override object? Normalize(object? value)
    {
        if (value is not T typed) return null;
        if (Choices.Count > 0 && !Choices.Any(c => c.Value.Equals(typed))) return null;
        if (typeof(T).IsEnum && !Enum.IsDefined(typeof(T), typed)) return null;
        if (IsValid is not null && !IsValid(typed)) return null;
        return typed switch
        {
            double number => double.IsFinite(number) ? Math.Clamp(number, Minimum, Maximum) : null,
            int number => Math.Clamp(number, (int)Minimum, (int)Maximum),
            _ => typed,
        };
    }
}

/// <summary>Values of settings as JSON, in the database and in files.</summary>
public static class SettingJson
{
    private static readonly System.Text.Json.JsonSerializerOptions Options = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static string Write(SettingDefinition setting, object value) => System.Text.Json.JsonSerializer.Serialize(value, setting.ValueType, Options);

    /// <returns>The usable value, or null if the text is malformed or out of range.</returns>
    public static object? Read(SettingDefinition setting, string json)
    {
        try { return setting.Normalize(System.Text.Json.JsonSerializer.Deserialize(json, setting.ValueType, Options)); }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

public interface ISettingsService
{
    T Get<T>(Setting<T> setting) where T : notnull;
    object GetValue(SettingDefinition setting);

    /// <exception cref="ArgumentException">The value is not valid for the setting.</exception>
    void SetValue(SettingDefinition setting, object value);

    bool IsModified(SettingDefinition setting);
    void Reset(SettingDefinition setting);

    /// <summary>Raised on the thread that made the change.</summary>
    event Action<SettingDefinition>? Changed;

    /// <summary>Waits until every change made so far is stored.</summary>
    Task FlushAsync();
}

public static class SettingsServiceExtensions
{
    public static void Set<T>(this ISettingsService settings, Setting<T> setting, T value) where T : notnull => settings.SetValue(setting, value);
}

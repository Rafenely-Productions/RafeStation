using System.Text.Json;
using Microsoft.Maui.Storage;
using Rafenely.UI.Foundation.Abstractions;

namespace RafeStation.App.Services;

/// <summary>
/// .NET MAUI implementation of <see cref="IPreferencesStore"/> backed by
/// <see cref="Microsoft.Maui.Storage.Preferences"/>.
/// </summary>
public sealed class MauiPreferencesStore : IPreferencesStore
{
    private readonly IPreferences _preferences;

    /// <summary>
    /// Initializes a new instance of the <see cref="MauiPreferencesStore"/> class using <see cref="Preferences.Default"/>.
    /// </summary>
    public MauiPreferencesStore()
        : this(Preferences.Default)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MauiPreferencesStore"/> class with a custom MAUI preferences backend.
    /// </summary>
    /// <param name="preferences">The MAUI <see cref="IPreferences"/> provider.</param>
    public MauiPreferencesStore(IPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        _preferences = preferences;
    }

    /// <inheritdoc />
    public T Get<T>(string key, T defaultValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (!_preferences.ContainsKey(key))
        {
            return defaultValue;
        }

        if (typeof(T) == typeof(string))
        {
            var fallback = defaultValue is string s ? s : string.Empty;
            var stored = _preferences.Get(key, fallback);
            return stored is T typed ? typed : defaultValue;
        }

        if (typeof(T) == typeof(bool))
        {
            var fallback = defaultValue is bool b && b;
            return (T)(object)_preferences.Get(key, fallback);
        }

        if (typeof(T) == typeof(int))
        {
            var fallback = defaultValue is int i ? i : 0;
            return (T)(object)_preferences.Get(key, fallback);
        }

        if (typeof(T) == typeof(long))
        {
            var fallback = defaultValue is long l ? l : 0L;
            return (T)(object)_preferences.Get(key, fallback);
        }

        if (typeof(T) == typeof(double))
        {
            var fallback = defaultValue is double d ? d : 0d;
            return (T)(object)_preferences.Get(key, fallback);
        }

        if (typeof(T) == typeof(float))
        {
            var fallback = defaultValue is float f ? f : 0f;
            return (T)(object)_preferences.Get(key, fallback);
        }

        if (typeof(T) == typeof(DateTime))
        {
            var fallback = defaultValue is DateTime dt ? dt : default;
            return (T)(object)_preferences.Get(key, fallback);
        }

        var rawJson = _preferences.Get(key, string.Empty);
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return defaultValue;
        }

        try
        {
            var deserialized = JsonSerializer.Deserialize<T>(rawJson);
            return deserialized is not null ? deserialized : defaultValue;
        }
        catch (JsonException)
        {
            return defaultValue;
        }
    }

    /// <inheritdoc />
    public void Set<T>(string key, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (value is null)
        {
            _preferences.Remove(key);
            return;
        }

        switch (value)
        {
            case string s:
                _preferences.Set(key, s);
                break;
            case bool b:
                _preferences.Set(key, b);
                break;
            case int i:
                _preferences.Set(key, i);
                break;
            case long l:
                _preferences.Set(key, l);
                break;
            case double d:
                _preferences.Set(key, d);
                break;
            case float f:
                _preferences.Set(key, f);
                break;
            case DateTime dt:
                _preferences.Set(key, dt);
                break;
            default:
                _preferences.Set(key, JsonSerializer.Serialize(value));
                break;
        }
    }

    /// <inheritdoc />
    public bool ContainsKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _preferences.ContainsKey(key);
    }

    /// <inheritdoc />
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _preferences.Remove(key);
    }
}

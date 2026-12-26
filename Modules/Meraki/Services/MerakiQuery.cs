using System.Collections;
using System.Globalization;

namespace MerakiMcp.Modules.Meraki.Services;

/// <summary>Query parameters in order; an array parameter is one <c>name[]</c> pair per value, as Meraki expects.</summary>
internal sealed class MerakiQuery : IEnumerable<KeyValuePair<string, string>> {
    private readonly List<KeyValuePair<string, string>> _pairs = [];

    public int Count => _pairs.Count;

    /// <summary>Sets a single value; null leaves the parameter out.</summary>
    public MerakiQuery Add(string name, string? value) {
        Remove(name);
        if (value is not null) {
            _pairs.Add(new(name, value));
        }
        return this;
    }

    public MerakiQuery Add(string name, int? value) => Add(name, value?.ToString(CultureInfo.InvariantCulture));

    public MerakiQuery Add(string name, bool? value) => Add(name, value switch { true => "true", false => "false", _ => null });

    public MerakiQuery AddArray(string name, IEnumerable<string>? values) {
        Remove(name);
        _pairs.AddRange((values ?? []).Select(v => new KeyValuePair<string, string>(ArrayName(name), v)));
        return this;
    }

    public void Remove(string name) => _pairs.RemoveAll(p => string.Equals(BareName(p.Key), BareName(name), StringComparison.OrdinalIgnoreCase));

    public bool Contains(string name) => Value(name) is not null;

    public string? Value(string name) =>
        _pairs.Where(p => string.Equals(BareName(p.Key), BareName(name), StringComparison.OrdinalIgnoreCase)).Select(p => p.Value).FirstOrDefault();

    public MerakiQuery Copy() {
        var copy = new MerakiQuery();
        copy._pairs.AddRange(_pairs);
        return copy;
    }

    internal static string BareName(string name) => name.EndsWith("[]", StringComparison.Ordinal) ? name[..^2] : name;

    private static string ArrayName(string name) => BareName(name) + "[]";

    public override string ToString() =>
        string.Join('&', _pairs.Select(p => Uri.EscapeDataString(p.Key).Replace("%5B%5D", "[]", StringComparison.Ordinal) + "=" + Uri.EscapeDataString(p.Value)));

    /// <summary>The same text for the same parameters in any order.</summary>
    internal string Canonical() =>
        string.Join('&', _pairs.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)).Order(StringComparer.Ordinal));

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _pairs.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

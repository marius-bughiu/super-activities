using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Globalization;

namespace Super.Activities;

/// <summary>Named values of a dictionary, a JSON object or a data row.</summary>
internal abstract class TemplateMap
{
    private static readonly ConcurrentDictionary<Type, Type?> Readers = new();

    /// <summary>The named values, or null if the value has no names that a template can read.</summary>
    internal static TemplateMap? Of(object? value) => value switch
    {
        null or string => null,
        DataRow row => new RowMap(row),
        IDictionary dictionary => new DictionaryMap(dictionary),
        // Covers JObject, JsonObject and ExpandoObject. Their value types differ.
        IEnumerable => Readers.GetOrAdd(value.GetType(), static type => type.GetInterfaces().FirstOrDefault(IsNamed) is { } named
            ? typeof(NamedMap<>).MakeGenericType(named.GetGenericArguments()[1]) : null) is { } reader ? (TemplateMap)Activator.CreateInstance(reader, value)! : null,
        _ => null
    };

    private static bool IsNamed(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDictionary<,>) && type.GetGenericArguments()[0] == typeof(string);

    internal abstract bool TryGet(string name, out object? value);
    internal abstract IEnumerable<(object Key, object? Value)> Entries { get; }
    internal abstract bool IsEmpty { get; }

    private sealed class RowMap(DataRow row) : TemplateMap
    {
        internal override bool TryGet(string name, out object? value)
        {
            // The index of the table compares names in the culture of the computer.
            foreach (DataColumn column in row.Table.Columns)
            {
                if (column.ColumnName != name) continue;
                value = row[column];
                return true;
            }
            value = null;
            return false;
        }

        internal override bool IsEmpty => row.Table.Columns.Count == 0;
        internal override IEnumerable<(object, object?)> Entries => row.Table.Columns.Cast<DataColumn>().Select(column => ((object)column.ColumnName, (object?)row[column]));
    }

    private sealed class DictionaryMap(IDictionary dictionary) : TemplateMap
    {
        internal override bool TryGet(string name, out object? value)
        {
            var found = dictionary.Contains(name);
            value = found ? dictionary[name] : null;
            return found;
        }

        internal override bool IsEmpty => dictionary.Count == 0;
        internal override IEnumerable<(object, object?)> Entries =>
            IsUnordered(dictionary) ? Read().OrderBy(entry => Convert.ToString(entry.Key, CultureInfo.InvariantCulture), StringComparer.Ordinal) : Read();

        private IEnumerable<(object Key, object? Value)> Read()
        {
            var reader = dictionary.GetEnumerator();
            while (reader.MoveNext()) yield return (reader.Key, reader.Value);
        }

        // These use the hash codes of the keys, which are different in each process.
        private static bool IsUnordered(IDictionary dictionary) =>
            dictionary is Hashtable || dictionary.GetType().Namespace is "System.Collections.Concurrent" or "System.Collections.Immutable";
    }

    private sealed class NamedMap<T>(IDictionary<string, T> dictionary) : TemplateMap
    {
        internal override bool TryGet(string name, out object? value)
        {
            var found = dictionary.TryGetValue(name, out var item);
            value = item;
            return found;
        }

        internal override bool IsEmpty => dictionary.Count == 0;
        internal override IEnumerable<(object, object?)> Entries => dictionary.Select(entry => ((object)entry.Key, (object?)entry.Value));
    }
}

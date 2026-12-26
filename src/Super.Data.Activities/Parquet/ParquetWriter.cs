using System.Buffers.Binary;

namespace Super.Data.Activities;

/// <summary>Writes rows as a Parquet file with plain encoding. Keeps one compressed row group in memory.</summary>
internal sealed class ParquetWriter
{
    private const int PageBytes = 1 << 20;
    private const int PageRows = 20_000;
    /// <summary>A row group also ends here, so that wide text cannot fill the memory.</summary>
    private const long GroupBytes = 256L << 20;

    private readonly FileStream _file;
    private readonly DataField[] _fields;
    private readonly ParquetCompression _compression;
    private readonly int _groupRows;
    private readonly long _groupBytes;
    private readonly Column[] _columns;
    private readonly List<(long Rows, (long Start, long Size, long Stored, long Values)[] Columns)> _groups = [];
    private int _rows;

    internal ParquetWriter(FileStream file, DataField[] fields, ParquetCompression compression, int groupRows, long groupBytes = GroupBytes)
    {
        (_file, _fields, _compression, _groupRows, _groupBytes) = (file, fields, compression, groupRows, groupBytes);
        if (fields.Length == 0) throw new ArgumentException("A Parquet file needs at least one column.");
        // The reader counts the root of the schema too.
        if (fields.Length >= Limits.SchemaNodes) throw new ArgumentException($"A Parquet file can have {Limits.SchemaNodes - 1} columns.");
        foreach (var field in fields)
            if (field.Type.Kind == ColumnKind.Json) throw new ArgumentException($"Column '{field.Name}' has the type json, which only Avro files can store. Use string.");
        if (fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != fields.Length) throw new ArgumentException("Two columns have the same name.");
        _columns = [.. fields.Select(field => new Column(field, this))];
        _file.Write("PAR1"u8);
    }

    internal long Rows { get; private set; }

    /// <summary>Adds a row. DBNull and null are the same.</summary>
    internal void Add(IReadOnlyList<object?> row)
    {
        long buffered = 0;
        for (int i = 0; i < _columns.Length; i++)
        {
            try { _columns[i].Add(row[i] is DBNull ? null : row[i]); }
            catch (Exception error) when (error is FormatException or OverflowException or InvalidDataException) { throw ValueProblem.At(error, _fields[i], Rows + 1); }
            buffered += _columns[i].Buffered;
        }
        Rows++;
        // One row can hold many megabytes, so look after every row.
        if (++_rows == _groupRows || buffered > _groupBytes) EndGroup();
    }

    /// <summary>Writes the last row group and the footer.</summary>
    internal void Finish()
    {
        if (_rows > 0) EndGroup();
        using var footer = new MemoryStream();
        WriteMetadata(new(footer));
        _file.Write(footer.GetBuffer(), 0, (int)footer.Length);
        Span<byte> tail = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(tail, (int)footer.Length);
        "PAR1"u8.CopyTo(tail[4..]);
        _file.Write(tail);
    }

    private void EndGroup()
    {
        var chunks = new (long, long, long, long)[_columns.Length];
        for (int i = 0; i < _columns.Length; i++)
        {
            long start = _file.Position;
            var (size, pages) = _columns[i].End();
            pages.WriteTo(_file);
            chunks[i] = (start, size, pages.Length, _rows);
            Clear(pages);
        }
        _groups.Add((_rows, chunks));
        _rows = 0;
    }

    // Keeps a buffer of normal size for the next page, but not one of a few large values.
    private static void Clear(MemoryStream buffer)
    {
        buffer.SetLength(0);
        if (buffer.Capacity > 16 * PageBytes) buffer.Capacity = 0;
    }

    private byte[] Compress(ReadOnlySpan<byte> data) => _compression switch
    {
        ParquetCompression.Snappy => Compression.Snappy(data),
        ParquetCompression.Gzip => Compression.Gzip(data),
        ParquetCompression.Zstandard => Compression.Zstandard(data),
        _ => data.ToArray()
    };

    private void WriteMetadata(ThriftWriter thrift)
    {
        thrift.Item(() =>
        {
            thrift.Integer(1, 2);
            thrift.List(2, ThriftType.Struct, [null, .. _columns], column => thrift.Item(() =>
            {
                if (column is null)
                {
                    thrift.Text(4, "schema");
                    thrift.Integer(5, _columns.Length);
                }
                else column.WriteSchema(thrift);
            }));
            thrift.Long(3, Rows);
            thrift.List(4, ThriftType.Struct, _groups, group => thrift.Item(() =>
            {
                thrift.List(1, ThriftType.Struct, group.Columns.Zip(_columns).ToArray(), pair => thrift.Item(() =>
                {
                    var (chunk, column) = pair;
                    thrift.Long(2, chunk.Start);
                    thrift.Struct(3, () =>
                    {
                        thrift.Integer(1, (int)column.Physical);
                        thrift.List(2, ThriftType.I32, [0, 3], encoding => thrift.Item(encoding));
                        thrift.List(3, ThriftType.Binary, [column.Name], thrift.Item);
                        thrift.Integer(4, (int)(_compression switch
                        {
                            ParquetCompression.Snappy => ParquetCodec.Snappy,
                            ParquetCompression.Gzip => ParquetCodec.Gzip,
                            ParquetCompression.Zstandard => ParquetCodec.Zstandard,
                            _ => ParquetCodec.None
                        }));
                        thrift.Long(5, chunk.Values);
                        thrift.Long(6, chunk.Size);
                        thrift.Long(7, chunk.Stored);
                        thrift.Long(9, chunk.Start);
                    });
                }));
                thrift.Long(2, group.Columns.Sum(chunk => chunk.Size));
                thrift.Long(3, group.Rows);
            }));
            if (FileTypes.Write(_fields, FileTypes.Parquet) is { } types)
                thrift.List(5, ThriftType.Struct, [types], value => thrift.Item(() =>
                {
                    thrift.Text(1, ParquetMetadata.TypesKey);
                    thrift.Text(2, value);
                }));
            // Readers of the Java library parse this form.
            thrift.Text(6, $"super-data-activities version {typeof(ParquetWriter).Assembly.GetName().Version!.ToString(3)}");
        });
    }

    private sealed class Column
    {
        private readonly DataField _field;
        private readonly ColumnType _type;
        private readonly ParquetWriter _writer;
        private readonly int _length;
        private readonly MemoryStream _values = new(), _pages = new();
        private readonly List<bool> _defined = [];
        private int _booleans;
        private byte _bits;
        private long _size;

        internal Column(DataField field, ParquetWriter writer)
        {
            (_field, _type, _writer) = (field, FileTypes.Parquet(field.Type), writer);
            (Physical, _length) = _type.Kind switch
            {
                ColumnKind.Boolean => (PhysicalType.Boolean, 0),
                ColumnKind.Int64 or ColumnKind.UInt64 or ColumnKind.Timestamp or ColumnKind.TimestampUtc => (PhysicalType.Int64, 8),
                ColumnKind.Time => _type.Unit == TimeUnit.Milliseconds ? (PhysicalType.Int32, 4) : (PhysicalType.Int64, 8),
                ColumnKind.Float => (PhysicalType.Float, 4),
                ColumnKind.Double => (PhysicalType.Double, 8),
                ColumnKind.Decimal => _type.Precision <= 9 ? (PhysicalType.Int32, 4) : _type.Precision <= 18 ? (PhysicalType.Int64, 8)
                    : (PhysicalType.FixedByteArray, DecimalBytes(_type.Precision)),
                ColumnKind.Uuid => (PhysicalType.FixedByteArray, 16),
                ColumnKind.String or ColumnKind.Binary => (PhysicalType.ByteArray, 0),
                _ => (PhysicalType.Int32, 4)
            };
        }

        internal PhysicalType Physical { get; }
        internal string Name => _field.Name;
        internal long Buffered => _values.Length + _pages.Length;

        internal static int DecimalBytes(int precision) => (System.Numerics.BigInteger.Pow(10, precision) - 1).GetByteCount();

        internal void Add(object? value)
        {
            if (value is null && !_field.Nullable) throw new FormatException("is empty, but the column does not allow null");
            // Convert first. A failed value then changes nothing.
            var cell = value is null ? default : Cell.From(value, _field.Type);
            _defined.Add(value is not null);
            if (value is not null) Write(cell);
            if (_values.Length >= PageBytes || _defined.Count >= PageRows) EndPage();
        }

        private void Write(Cell cell)
        {
            Span<byte> buffer = stackalloc byte[16];
            switch (Physical)
            {
                case PhysicalType.Boolean:
                    if (cell.Bits != 0) _bits |= (byte)(1 << _booleans);
                    if (++_booleans == 8) FlushBits();
                    break;
                case PhysicalType.ByteArray:
                    Limits.Check(cell.Bytes.Length, Limits.Value, "a value");
                    BinaryPrimitives.WriteInt32LittleEndian(buffer, cell.Bytes.Length);
                    _values.Write(buffer[..4]);
                    _values.Write(cell.Bytes);
                    break;
                default:
                    var target = buffer[.._length];
                    if (_type.Kind == ColumnKind.Decimal)
                    {
                        // Extend the sign to the full width.
                        target.Fill(cell.Bytes[0] >= 128 ? (byte)255 : (byte)0);
                        cell.Bytes.CopyTo(target[(_length - cell.Bytes.Length)..]);
                        if (Physical != PhysicalType.FixedByteArray) target.Reverse();
                    }
                    else if (Physical == PhysicalType.FixedByteArray) cell.Bytes.CopyTo(target);
                    else if (_length == 4) BinaryPrimitives.WriteInt32LittleEndian(target, unchecked((int)cell.Bits));
                    else BinaryPrimitives.WriteInt64LittleEndian(target, cell.Bits);
                    _values.Write(target);
                    break;
            }
        }

        private void FlushBits()
        {
            _values.WriteByte(_bits);
            (_bits, _booleans) = (0, 0);
        }

        private void EndPage()
        {
            if (_defined.Count == 0) return;
            if (_booleans > 0) FlushBits();
            using var body = new MemoryStream();
            if (_field.Nullable) WriteLevels(body);
            _values.WriteTo(body);
            var data = body.GetBuffer().AsSpan(0, (int)body.Length);
            var stored = _writer.Compress(data);
            int size = data.Length, count = _defined.Count;
            long start = _pages.Length;
            var thrift = new ThriftWriter(_pages);
            thrift.Item(() =>
            {
                thrift.Integer(1, 0);
                thrift.Integer(2, size);
                thrift.Integer(3, stored.Length);
                thrift.Integer(4, unchecked((int)Crc32.Compute(stored)));
                thrift.Struct(5, () =>
                {
                    thrift.Integer(1, count);
                    thrift.Integer(2, 0);
                    thrift.Integer(3, 3);
                    thrift.Integer(4, 3);
                });
            });
            _size += _pages.Length - start + size;
            _pages.Write(stored);
            Clear(_values);
            _defined.Clear();
        }

        // Tells which rows have a value. One run is enough for a column without gaps, otherwise one bit per row.
        private void WriteLevels(MemoryStream body)
        {
            using var levels = new MemoryStream();
            if (_defined.TrueForAll(one => one) || _defined.TrueForAll(one => !one))
            {
                ThriftWriter.Varint(levels, (ulong)_defined.Count << 1);
                levels.WriteByte(_defined[0] ? (byte)1 : (byte)0);
            }
            else
            {
                int groups = (_defined.Count + 7) / 8;
                ThriftWriter.Varint(levels, (ulong)groups << 1 | 1);
                var bits = new byte[groups];
                for (int i = 0; i < _defined.Count; i++)
                    if (_defined[i]) bits[i >> 3] |= (byte)(1 << (i & 7));
                levels.Write(bits);
            }
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, (int)levels.Length);
            body.Write(length);
            levels.WriteTo(body);
        }

        /// <summary>Ends the column chunk and returns its uncompressed size and its pages.</summary>
        internal (long Size, MemoryStream Pages) End()
        {
            EndPage();
            long size = _size;
            _size = 0;
            return (size, _pages);
        }

        internal void WriteSchema(ThriftWriter thrift)
        {
            thrift.Integer(1, (int)Physical);
            if (Physical == PhysicalType.FixedByteArray) thrift.Integer(2, _length);
            thrift.Integer(3, _field.Nullable ? 1 : 0);
            thrift.Text(4, _field.Name);
            // Older readers know only the converted types.
            int converted = _type.Kind switch
            {
                ColumnKind.String => 0,
                ColumnKind.Decimal => 5,
                ColumnKind.Date => 6,
                ColumnKind.TimestampUtc when _type.Unit != TimeUnit.Nanoseconds => 9 + (int)_type.Unit,
                ColumnKind.UInt8 or ColumnKind.UInt16 or ColumnKind.UInt32 or ColumnKind.UInt64 => 11 + (_type.Kind - ColumnKind.UInt8),
                ColumnKind.Int8 or ColumnKind.Int16 => 15 + (_type.Kind - ColumnKind.Int8),
                _ => -1
            };
            if (converted >= 0) thrift.Integer(6, converted);
            if (_type.Kind == ColumnKind.Decimal)
            {
                thrift.Integer(7, _type.Scale);
                thrift.Integer(8, _type.Precision);
            }
            Action? parameters = null;
            int logical = 0;
            switch (_type.Kind)
            {
                case ColumnKind.String: logical = 1; break;
                case ColumnKind.Date: logical = 6; break;
                case ColumnKind.Uuid: logical = 14; break;
                case ColumnKind.Decimal:
                    (logical, parameters) = (5, () =>
                    {
                        thrift.Integer(1, _type.Scale);
                        thrift.Integer(2, _type.Precision);
                    });
                    break;
                case ColumnKind.Time or ColumnKind.Timestamp or ColumnKind.TimestampUtc:
                    (logical, parameters) = (_type.Kind == ColumnKind.Time ? 7 : 8, () =>
                    {
                        thrift.Boolean(1, _type.Kind == ColumnKind.TimestampUtc);
                        thrift.Struct(2, () => thrift.Struct((int)_type.Unit + 1, () => { }));
                    });
                    break;
                case ColumnKind.Int8 or ColumnKind.Int16 or (>= ColumnKind.UInt8 and <= ColumnKind.UInt64):
                    bool signed = _type.Kind < ColumnKind.UInt8;
                    (logical, parameters) = (10, () =>
                    {
                        thrift.Integer(1, 8 << _type.Kind - (signed ? ColumnKind.Int8 : ColumnKind.UInt8), ThriftType.Byte);
                        thrift.Boolean(2, signed);
                    });
                    break;
            }
            if (logical > 0) thrift.Struct(10, () => thrift.Struct(logical, parameters ?? (() => { })));
        }
    }
}

/// <summary>Names the place of a value that cannot be written, but never the value.</summary>
internal static class ValueProblem
{
    internal static ArgumentException At(Exception error, DataField field, long row) => new(FormattableString.Invariant(
        $"Row {row}, column '{field.Name}': the value {(error is OverflowException ? $"is outside the range of {field.Type}" : error.Message.TrimEnd('.'))}."));
}

namespace Super.DataProtection.Activities;

/// <summary>Where <see cref="RedactText"/> found a sensitive value. It never holds the value.</summary>
public sealed class SensitiveFinding
{
    /// <summary>Creates a finding.</summary>
    public SensitiveFinding(string type, int offset, int length)
    {
        Type = type;
        Offset = offset;
        Length = length;
    }

    /// <summary>
    /// Name of the detector, or regex-1 to regex-8 for a pattern. Findings that touch the same
    /// characters become one finding named overlap. The name limit means that the
    /// whole text was withheld, or one value of a JSON text.
    /// </summary>
    public string Type { get; }

    /// <summary>Position of the first character in the original text, starting at 0.</summary>
    public int Offset { get; }

    /// <summary>Number of characters in the original text.</summary>
    public int Length { get; }

    /// <summary>Describes the finding for a log message.</summary>
    public override string ToString() => $"{Type} at {Offset}, length {Length}";
}

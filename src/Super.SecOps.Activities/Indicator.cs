namespace Super.SecOps.Activities;

/// <summary>Kind of an <see cref="Indicator"/>. New kinds can be added at the end.</summary>
public enum IndicatorType
{
    /// <summary>IPv4 address, or a range such as 203.0.113.0/24.</summary>
    IPv4,
    /// <summary>IPv6 address, or a range such as 2001:db8::/32.</summary>
    IPv6,
    /// <summary>Domain or host name.</summary>
    Domain,
    /// <summary>URL.</summary>
    Url,
    /// <summary>Email address.</summary>
    Email,
    /// <summary>MD5 hash in hexadecimal form.</summary>
    Md5,
    /// <summary>SHA-1 hash in hexadecimal form.</summary>
    Sha1,
    /// <summary>SHA-256 hash in hexadecimal form.</summary>
    Sha256,
    /// <summary>CVE identifier of a vulnerability.</summary>
    Cve,
    /// <summary>MITRE ATT&amp;CK technique or sub-technique identifier.</summary>
    AttackTechnique
}

/// <summary>
/// Facts that help to judge an <see cref="Indicator"/>. A value can have several. New hints can be added,
/// so test single flags instead of comparing the whole value.
/// </summary>
[Flags]
public enum IndicatorHints
{
    /// <summary>Nothing unusual.</summary>
    None = 0,
    /// <summary>The address or name is private, reserved, or used in documentation. It does not exist on the public internet.</summary>
    NonPublicHost = 1,
    /// <summary>The last part of the name is not in the Public Suffix List.</summary>
    UnlistedSuffix = 2,
    /// <summary>The text looks like a file name, for example setup.zip.</summary>
    LikelyFileName = 4,
    /// <summary>The text looks like a version number, for example version 1.2.3.4.</summary>
    LikelyVersion = 8,
    /// <summary>The text looks like code, a product name, a commit or two sentences without a space.</summary>
    LikelyCodeOrProse = 16,
    /// <summary>The IPv4 address was written in octal, hexadecimal or shortened form.</summary>
    UnusualAddressForm = 32,
    /// <summary>The name has characters outside ASCII. The normalized value has its Punycode form.</summary>
    InternationalName = 64,
    /// <summary>One part of the name mixes alphabets with similar letters, such as Latin and Cyrillic.</summary>
    MixedScripts = 128,
    /// <summary>The text had invisible characters inside the indicator.</summary>
    HiddenCharacters = 256,
    /// <summary>The URL had no scheme. The normalized value assumes http.</summary>
    AssumedScheme = 512
}

/// <summary>One indicator of compromise found in a text, a list or a STIX bundle.</summary>
public sealed record Indicator
{
    /// <summary>Kind of the indicator.</summary>
    public IndicatorType Type { get; init; }

    /// <summary>The indicator exactly as the source has it, including any defanging.</summary>
    public string Value { get; init; } = "";

    /// <summary>
    /// Live form for comparisons. Names are in lower case and Punycode, addresses are in their shortest form
    /// and hashes are in lower case. Defang it before you show it to people.
    /// </summary>
    public string Normalized { get; init; } = "";

    /// <summary>Zero-based position of <see cref="Value"/> in the source text. Zero for single values and STIX bundles.</summary>
    public int Offset { get; init; }

    /// <summary>True when the source had the indicator in a defanged form.</summary>
    public bool IsDefanged { get; init; }

    /// <summary>Facts that help to judge the indicator.</summary>
    public IndicatorHints Hints { get; init; }
}

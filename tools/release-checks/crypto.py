"""Compare the cryptography inventory with the algorithms that shipped code names.

This reads the names in source text. The page lists what they cannot show.
"""

from pathlib import Path
import re
import sys


ROOT = Path(__file__).resolve().parents[2]
PAGE = "docs/security/cryptography.md"

# A constructor call, where the type can follow its namespace, and a call with several arguments.
NEW = r"new (?:\w+\.)*"
SEVERAL = r"\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*(?=,)"
# Each name in the first column of the table, with the .NET names that stand for it.
# test_crypto.py compares them with every cryptography type in the .NET 10 runtime.
ALGORITHMS = {
    "AES": r"Aes\w*|Rijndael\w*",
    "ChaCha20-Poly1305": r"ChaCha20Poly1305",
    "CMS": r"\w+Cms|Cms\w+|Rfc3161\w+",
    "CNG key": r"Cng\w+",
    "COSE": r"Cose\w+",
    "DES": r"DES(?:CryptoServiceProvider)?",
    "DPAPI": r"ProtectedData|ProtectedMemory",
    "DSA": r"(?:Get)?DSA\w*",
    "ECDH": r"(?:Get)?ECDiffieHellman\w*",
    "ECDSA": r"(?:Get)?ECDsa\w*",
    "HKDF": r"HKDF",
    "HMAC-SHA-256": r"HMACSHA256",
    "HMAC-SHA-384": r"HMACSHA384",
    "HMAC-SHA-512": r"HMACSHA512",
    "Kerberos or NTLM": r"Negotiate(?:Stream|Authentication)\w*",
    "KMAC": r"Kmac\w+",
    "MD5": r"\w*MD5\w*",
    "ML-DSA": r"(?:Composite)?MLDsa\w*",
    "ML-KEM": r"MLKem\w*",
    "PBKDF2": r"Rfc2898DeriveBytes",
    "PEM private key": rf"CreateFromPemFile|CreateFromPem{SEVERAL}|\w*EncryptedPem\w*",
    "PKCS#8": r"\w*EncryptedPkcs8\w*|Pkcs8\w+",
    "PKCS#12": rf"X509KeyStorageFlags|\w*Pkcs12\w*|X509ContentType\.Pfx|{NEW}X509Certificate2{SEVERAL}"
               rf"|X509.*\.Import{SEVERAL}",
    "Random numbers": r"RandomNumberGenerator|RNGCryptoServiceProvider",
    "RC2": r"RC2\w*",
    "RSA": r"(?:Get)?RSA\w*",
    "SHA-1": r"\w*SHA1(?!\d)\w*|\w+Algorithm\.(?:Capi|Short)?Sha1",
    "SHA-1 thumbprint": r"X509FindType\.FindByThumbprint|(?<=\.)Thumbprint|GetCertHash(?:String)?\(\)",
    "SHA-256": r"SHA256\w*",
    "SHA-384": r"SHA384\w*",
    "SHA-512": r"SHA512\w*",
    "SHA-3": r"(?:HMAC)?SHA3_\w+|Shake(?:128|256)",
    "SLH-DSA": r"SlhDsa\w*",
    "SP 800-108": r"SP800108\w+",
    "TLS": rf"Ssl\w+|Quic\w+|(?:Sockets|Win)HttpHandler|HttpClientHandler|{NEW}HttpClient|\w*WebRequest"
           r"|WebClient|ClientWebSocket|SmtpClient|ServicePointManager|TlsCipherSuite|CipherSuitesPolicy"
           r"|EncryptionPolicy|\w+Certificate(?:Selection|Validation)Callback|ServerOptionsSelectionCallback",
    "TripleDES": r"\w*Triple(?:DES|Des)\w*",
    "X.509": r"X509(?:Chain|SignatureGenerator|SubjectKeyIdentifier)\w*|X509.*\.Verify\(\)"
             r"|CertificateRe(?:quest|vocationListBuilder)\w*",
    "XML signature or encryption": r"(?:Signed|Encrypted)Xml|Cryptography\.Xml",
    # A string, an object identifier or an old default can select a weak algorithm. The default
    # PFX export can use TripleDES with SHA-1.
    "an unnamed algorithm": r"(?:\w+Algorithm|HMAC)\.Create|CreateFromName|(?:Try)?FromOid|SetHashAlgorithm"
                            r"|PasswordDeriveBytes|PKCS1MaskGenerationMethod"
                            r"|Export\((?:\w+: )?X509ContentType\.(?:Pfx|Pkcs12)"
                            rf"|{NEW}(?:HashAlgorithmName|Rfc2898DeriveBytes)",
}
# CA5350 and CA5351 stop the build for these types, but miss HashAlgorithmName.MD5 and OaepSHA1.
FORBIDDEN = {"DES", "MD5", "RC2", "SHA-1", "TripleDES", "an unnamed algorithm"}
EXCEPTION = ("src/Super.Cli/Sbom/SpdxSha1.cs", "SHA-1")
# Well-known libraries and native Windows functions. Allow one here after its decision record.
OUTSIDE = (r"(?:\w+\.)*(?:(?<!System\.Security\.)Cryptography|BouncyCastle|IdentityModel|Jose|Sodium|BCrypt"
           r"|[BN]?Crypt[A-Z]\w+)")

STRING = r'"(?:\\.|[^"\\\n])*"'
CHAR = r"'(?:\\.|[^'\\\n])+'"
HOLE = rf"""\{{(?!\{{)(?:[^{{}}"']|{STRING}|{CHAR}|\{{[^{{}}]*\}})*\}}"""
# Comments, strings and characters can mention a name without using it. Keep the text of
# new("MD5"), which selects an algorithm, and the code between the braces of an interpolated string.
TEXT = re.compile(rf"""
    (?P<keep> (?<=new\()"\w+"
      | \$+(?P<interpolated>"{{3,}}).*?(?P=interpolated)
      | (?P<holes> (?:\$@|@\$)"(?:""|\{{\{{|{HOLE}|[^"{{])*" | \$"(?:\\.|\{{\{{|{HOLE}|[^"\\{{\n])*" )
      | \$.* )  # Keep the rest of the file if the end of a string is unclear.
    | //[^\n]* | /\*.*?\*/ | (?P<raw>"{{3,}}).*?(?P=raw) | @"(?:[^"]|"")*" | {STRING} | {CHAR}""", re.S | re.X)


def contains(pattern, code):
    return re.search(rf"(?<!\w)(?:{pattern})(?!\w)", code)


def strip_text(match):
    if match["holes"]:
        # Skip the escaped braces {{ and }}. A hole can hold strings of its own.
        holes = re.findall(rf"\{{\{{|\}}\}}|({HOLE})", match["holes"])
        return " ".join(TEXT.sub(strip_text, hole) for hole in holes) or " "
    return match["keep"] or " "


def read_code(path):
    """Return the code of a file on one line, without its comments and strings."""
    code = " ".join(TEXT.sub(strip_text, path.read_text(encoding="utf-8")).split())
    # `client = new()` leaves out the type. Take it from `HttpClient client` in the same file.
    types = {}
    for kind, name in re.findall(r"([A-Z]\w*)\?? (\w+)", code):
        types.setdefault(name, set()).add(f"new {kind}")
    return re.sub(r"(\w+)((?:\([^()]*\))?(?: \{[^{}]*\})? (?:\?\?=|=>?) )new(?=\()",
                  lambda match: match[1] + match[2] + " ".join(sorted(types.get(match[1], ["new"]))), code)


def scan(root):
    """Return the allowed (file, algorithm) pairs in shipped code and a message for each forbidden name."""
    used, errors = set(), []
    for path in sorted((root / "src").rglob("*.cs")):
        file = path.relative_to(root).as_posix()
        if re.search("/(?:bin|obj)/", file):
            continue
        code = read_code(path)
        for name, pattern in ALGORITHMS.items():
            if not contains(pattern, code):
                continue
            if name in FORBIDDEN and (file, name) != EXCEPTION:
                errors.append(f"{file} uses {name}. The rules in {PAGE} forbid it in shipped code.")
            else:
                used.add((file, name))
        if library := contains(OUTSIDE, code):
            errors.append(f"{file} uses {library[0]}. Cryptography from outside .NET needs a decision record first."
                          f" See the rules in {PAGE}.")
    return used, errors


def read_table(root):
    """Return the (file, algorithm) pairs in the page and a message for each incomplete row."""
    listed, errors = set(), []
    _, table, _ = re.split("<!-- /?CRYPTO -->", (root / PAGE).read_text(encoding="utf-8"))
    header, _, *rows = table.strip().splitlines()
    for row in rows:
        cells = [cell.strip(" ?") for cell in row.strip().strip("|").split("|")]
        source = re.search(r"\(\.\./\.\./(src/[\w./-]+\.cs)\)", row)
        if source and all(cells) and len(cells) == header.count("|") - 1:
            listed.add((source[1], cells[0]))
        else:
            errors.append(f"{PAGE} has an incomplete row. Fill in every cell and link the source file.\n{row}")
    return listed, errors


def problems(root):
    """Describe each difference between the code and the table, with the edit that fixes it."""
    used, errors = scan(root)
    listed, incomplete = read_table(root)
    errors += incomplete
    for file, name in sorted(used - listed):
        errors.append(f"{PAGE} has no complete row for {name} in {file}. Add this one and replace each ?.\n"
                      f"| {name} |{' ? |' * 5} [{Path(file).name}](../../{file}) | ? |")
    for file, name in sorted(listed - used):
        errors.append(f"{PAGE} lists {name} in {file}, but the code has no allowed use of it."
                      " Delete or correct the row.")
    return errors


if __name__ == "__main__":
    if errors := problems(ROOT):
        sys.exit("\n\n".join(errors))
    print(f"{PAGE} matches the algorithms named under src/.")

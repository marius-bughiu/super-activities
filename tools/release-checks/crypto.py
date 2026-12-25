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
# Each name in the first column of the table, with the .NET names that stand for it. The Kafka client
# adds SaslMechanism and SecurityProtocol. See docs/kafka-client.md.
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
    "SCRAM": r"SaslMechanism\.ScramSha\d+",
    "SHA-1": r"\w*SHA1(?!\d)\w*|\w+Algorithm\.(?:Capi|Short)?Sha1",
    "SHA-1 thumbprint": r"X509FindType\.FindByThumbprint|(?<=\.)Thumbprint|GetCertHash(?:String)?\(\)",
    "SHA-256": r"SHA256\w*",
    "SHA-384": r"SHA384\w*",
    "SHA-512": r"SHA512\w*",
    "SHA-3": r"(?:HMAC)?SHA3_\w+|Shake(?:128|256)",
    "SLH-DSA": r"SlhDsa\w*",
    "SP 800-108": r"SP800108\w+",
    "TLS": rf"Ssl\w+|SecurityProtocol\.\w*Ssl|Quic\w+|(?:Sockets|Win)HttpHandler|HttpClientHandler|{NEW}HttpClient"
           r"|\w*WebRequest|WebClient|ClientWebSocket|SmtpClient|ServicePointManager|TlsCipherSuite|CipherSuitesPolicy"
           r"|EncryptionPolicy|\w+Certificate(?:Selection|Validation)Callback|ServerOptionsSelectionCallback",
    "TripleDES": r"\w*Triple(?:DES|Des)\w*",
    "X.509": r"X509(?:Chain|SignatureGenerator|SubjectKeyIdentifier)\w*|X509.*\.Verify\(\)"
             r"|CertificateRe(?:quest|vocationListBuilder)\w*",
    "XML signature or encryption": r"(?:Signed|Encrypted)Xml|Cryptography\.Xml",
    # A string, an object identifier or an old default can select a weak algorithm. The default
    # PFX export can use TripleDES with SHA-1.
    "an unnamed algorithm": r"(?:\w+Algorithm|HMAC)\.Create|CreateFromName|(?:Try)?FromOid|SetHashAlgorithm"
                            r"|PasswordDeriveBytes|PKCS1MaskGenerationMethod"
                            r"|Export\([^;]*X509ContentType\.(?:Pfx|Pkcs12)"
                            rf"|{NEW}(?:HashAlgorithmName|Rfc2898DeriveBytes)",
}
# CA5350 and CA5351 stop the build for these types, but miss HashAlgorithmName.MD5 and OaepSHA1.
FORBIDDEN = {"DES", "MD5", "RC2", "SHA-1", "TripleDES", "an unnamed algorithm"}
# Formats that name SHA-1. Each file does nothing else and has a section in the page.
EXCEPTIONS = {("src/Super.Cli/Sbom/SpdxSha1.cs", "SHA-1"),
              ("src/Super.SecOps.Activities/Stix/StixSha1.cs", "SHA-1")}
# Well-known libraries and native Windows functions. Allow one here after its decision record.
OUTSIDE = (r"(?:\w+\.)*(?:(?<!System\.Security\.)Cryptography|BouncyCastle|IdentityModel|Jose|Sodium|BCrypt"
           r"|[BN]?Crypt[A-Z]\w+)")

# One piece of C#. A comment, a character or a string can mention a name without using it.
PIECE = re.compile(r"""
    (?P<skip> //[^\n]* | /\*.*?\*/ | \#[^\n]* | '(?:\\.|[^'\\\n])+' )
    | (?P<raw> \$*"{3,} ) | (?P<string> [$@]*" )
    | [^"'/$@\#()\[\]{}:]+ | .""", re.S | re.X)
BRACES = re.compile(r"\{+")


def contains(pattern, code):
    return re.search(rf"(?<!\w)(?:{pattern})(?!\w)", code)


def strip_text(source, at=0, close=""):
    """Return the code from one position up to `close`, and the position after it."""
    code, depth = [], 0
    while at < len(source):
        if close and not depth and source.startswith((close, ":"), at):
            # A colon starts the format of a value, as in {count:X2}.
            return "".join(code), source.index(close, at) + len(close)
        piece = PIECE.match(source, at)
        at = piece.end()
        if piece["skip"]:
            code.append(" ")
        elif piece["raw"] or piece["string"]:
            text, at = read_string(source, piece)
            code.append(text)
        else:
            depth += (piece[0] in "([{") - (piece[0] in ")]}")
            code.append(piece[0])
    if close:
        raise ValueError("The check cannot find the end of a value in a string.")
    return "".join(code), at


def read_string(source, start):
    """Return the code between the braces of a string or its text if it is one word, and the position after it."""
    dollars, quotes, verbatim = start[0].count("$"), start[0].lstrip("$@"), "@" in start[0]
    values, at = [], start.end()
    while at < len(source):
        if verbatim and source.startswith('""', at) or not (verbatim or start["raw"]) and source[at] == "\\":
            at += 2
        elif source.startswith(quotes, at):
            text = source[start.end():at]
            word = f'"{text}"' if not dollars and re.fullmatch(r"[\w-]+", text) else " "
            return " ".join(["", *values, ""]) if values else word, at + len(quotes)
        elif dollars and source[at] == "{":
            # In $"", two braces stand for one. In $$"""""", a value starts with the last two of a run.
            count = len(BRACES.match(source, at)[0])
            at += count
            if count >= dollars if start["raw"] else count % 2:
                value, at = strip_text(source, at, "}" * dollars)
                values.append(value)
        else:
            at += 1
    raise ValueError("The check cannot find the end of a string.")


def read_code(path):
    """Return the code of a file on one line, without its comments and strings.

    A space stays only between two words, so the patterns match however the code is laid out.
    """
    code = " ".join(strip_text(path.read_text(encoding="utf-8"))[0].split())
    code = re.sub(r"(?<!\w) | (?!\w)", "", code)
    # `client = new()` leaves out the type. Take it from `HttpClient client` in the same file.
    types = {}
    for kind, name in re.findall(r"([A-Z]\w*)(?: |\?(?=\w+[;=,(){]))(\w+)", code):
        types.setdefault(name, set()).add(f"new {kind}")
    code = re.sub(r"(\w+)((?:\([^()]*\))?(?:\{[^{}]*\})?(?:\?\?=|=>?))new(?=\()",
                  lambda match: match[1] + match[2] + " ".join(sorted(types.get(match[1], ["new"]))), code)
    # Without a type, a word can select an algorithm, as in CreateHash(new("MD5")).
    return re.sub(r'(?<!\bnew\()(?<!\bnew\(name:)"[\w-]+"', " ", code)


def scan(root):
    """Return the allowed (file, algorithm) pairs in shipped code and a message for each forbidden name."""
    used, errors = set(), []
    for path in sorted((root / "src").rglob("*.cs")):
        file = path.relative_to(root).as_posix()
        if re.search("/(?:bin|obj)/", file):
            continue
        try:
            code = read_code(path)
        except ValueError as error:
            errors.append(f"{file}: {error}")
            continue
        for name, pattern in ALGORITHMS.items():
            if not contains(pattern, code):
                continue
            if name in FORBIDDEN and (file, name) not in EXCEPTIONS:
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

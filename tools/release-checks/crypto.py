"""Compare the cryptography inventory with the algorithms that shipped code names.

This reads source text. It cannot check a key size or look inside a dependency.
"""

from pathlib import Path
import re
import sys


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = "tools/release-checks/crypto.py"
PAGE = "docs/security/cryptography.md"

# Each name in the first column of the table, with the .NET names that stand for it.
# The list covers the algorithms in .NET 10, so that a new use only needs a row.
ALGORITHMS = {
    "AES": r"Aes\w*|Rijndael\w*",
    "ChaCha20-Poly1305": r"ChaCha20Poly1305",
    "CMS": r"\w+Cms|Rfc3161\w+",
    "DES": r"DES(?:CryptoServiceProvider)?",
    "DPAPI": r"ProtectedData|ProtectedMemory",
    "DSA": r"DSA\w*",
    "ECDH": r"(?:Get)?ECDiffieHellman\w*",
    "ECDSA": r"(?:Get)?ECDsa\w*",
    "HKDF": r"HKDF",
    "HMAC-SHA-256": r"HMACSHA256",
    "HMAC-SHA-384": r"HMACSHA384",
    "HMAC-SHA-512": r"HMACSHA512",
    "Kerberos or NTLM": r"Negotiate(?:Stream|Authentication)\w*",
    "KMAC": r"Kmac\w+",
    "MD5": r"(?:HMAC)?MD5\w*",
    "ML-DSA": r"(?:Composite)?MLDsa\w*",
    "ML-KEM": r"MLKem\w*",
    "PBKDF2": r"Rfc2898DeriveBytes",
    "PKCS#12": r"X509KeyStorageFlags|\w*Pkcs12\w*",
    "Random numbers": r"RandomNumberGenerator|RNGCryptoServiceProvider",
    "RC2": r"RC2\w*",
    "RSA": r"(?:Get)?RSA\w*",
    "SHA-1": r"(?:HMAC|Oaep)?SHA1\w*",
    "SHA-1 thumbprint": r"FindByThumbprint|(?<=\.)Thumbprint|GetCertHash(?:String)?\(\)",
    "SHA-256": r"SHA256\w*",
    "SHA-384": r"SHA384\w*",
    "SHA-512": r"SHA512\w*",
    "SHA-3": r"(?:HMAC)?SHA3_\w+|Shake(?:128|256)",
    "SLH-DSA": r"SlhDsa\w*",
    "SP 800-108": r"SP800108\w+",
    "TLS": r"Ssl\w+|SocketsHttpHandler|HttpClientHandler|new HttpClient",
    "TripleDES": r"TripleDES\w*",
    "X.509": r"X509Chain\w*",
    # A string or an old default can select a weak algorithm.
    "an unnamed algorithm": r"(?:\w+Algorithm|HMAC)\.Create|CreateFromName"
                            r"|new (?:HashAlgorithmName|PasswordDeriveBytes|Rfc2898DeriveBytes)",
}
# CA5350 and CA5351 stop the build for these types, but miss HashAlgorithmName.MD5 and OaepSHA1.
FORBIDDEN = {"DES", "MD5", "RC2", "SHA-1", "TripleDES", "an unnamed algorithm"}
EXCEPTION = ("src/Super.Cli/Sbom/SpdxSha1.cs", "SHA-1")

NAMESPACE = r"System\.(?:Net\.Security|Security\.(?:Authentication|Cryptography))"
# These carry a certificate or an error, or clear memory. They run no algorithm.
NEUTRAL = r"X509Certificate2?|CryptographicException|AuthenticationException|ZeroMemory"
# Comments, strings and characters can mention a name without using it. An interpolated
# string can hold code, so keep it and the rest of its line.
TEXT = re.compile(r'''(?P<keep>\$+"{3,}.*?"{3,}|\$[^\n]*)|//[^\n]*|/\*.*?\*/|"{3,}.*?"{3,}'''
                  r'''|@"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])+\'''', re.S)


def contains(pattern, code):
    return re.search(rf"(?<!\w)(?:{pattern})(?!\w)", code)


def scan(root):
    """Return the allowed (file, algorithm) pairs in shipped code and a message for anything else."""
    used, errors = set(), []
    for path in sorted((root / "src").rglob("*.cs")):
        file = path.relative_to(root).as_posix()
        if re.search("/(?:bin|obj)/", file):
            continue
        code = TEXT.sub(lambda match: match["keep"] or " ", path.read_text(encoding="utf-8"))
        names = [name for name, pattern in ALGORITHMS.items() if contains(pattern, code)]
        for name in names:
            if name in FORBIDDEN and (file, name) != EXCEPTION:
                errors.append(f"{file} uses {name}. The rules in {PAGE} forbid it in shipped code.")
            else:
                used.add((file, name))
        if not names and contains(NAMESPACE, code) and not contains(NEUTRAL, code):
            errors.append(f"{file} uses cryptography that {SCRIPT} does not know. Add its .NET name there.")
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

"""Check the Public Suffix List in the repository and the tests that a new download must pass."""

import unittest

import update_psl


class UpdateTests(unittest.TestCase):
    def setUp(self):
        self.data = update_psl.LIST.read_bytes()

    def test_the_notice_names_the_bundled_version(self):
        self.assertEqual(update_psl.notice(*update_psl.inspect(self.data)), update_psl.NOTICE.read_text(encoding="utf-8"))

    def test_other_downloads_are_rejected(self):
        for name, data in {
            "sign-in page": b"<html>Sign in</html>",
            "stopped early": self.data[:len(self.data) // 2],
            "few rules": b"\n".join(line for line in self.data.splitlines() if line.startswith(b"//")),
            "no license": self.data.replace(b"https://mozilla.org/MPL/2.0/", b""),
            "no version": self.data.replace(b"// VERSION:", b"//"),
            "no commit": self.data.replace(b"// COMMIT:", b"//"),
            "not text": b"\xff" + self.data,
        }.items():
            with self.subTest(name), self.assertRaises(ValueError):
                update_psl.inspect(data)


if __name__ == "__main__":
    unittest.main()

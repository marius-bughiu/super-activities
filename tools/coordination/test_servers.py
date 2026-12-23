"""Check the only part of servers.py that a server cannot explain when it is wrong."""
import base64
import unittest
import urllib.parse

import servers


class ServersTest(unittest.TestCase):
    def test_token_matches_the_azure_sdk(self):
        # Azure.Storage.Blobs 12.24.1, AccountSasBuilder with the same account, key, permissions and expiry.
        sdk = ("sv=2025-05-05&ss=b&srt=co&se=2027-01-02T03%3A04%3A05Z&sp=w"
               "&sig=sjthy4SEhLIY7TdimOh35%2FFeY9%2BCc7JzCrSyceBZCq8%3D")
        token = servers.account_token("supertests", base64.b64encode(bytes(32)).decode(), "2027-01-02T03:04:05Z")
        self.assertEqual(urllib.parse.parse_qs(sdk), urllib.parse.parse_qs(token))


if __name__ == "__main__":
    unittest.main()

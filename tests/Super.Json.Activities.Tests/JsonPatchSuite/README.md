# RFC 6902 test suite

`tests.json` and `spec_tests.json` are unmodified files of
[json-patch/json-patch-tests](https://github.com/json-patch/json-patch-tests/tree/2a928f9044aad35c74e2788d498bcf2c6b91adea)
at commit `2a928f9044aad35c74e2788d498bcf2c6b91adea` of 21 February 2025.

Copyright 2014 The Authors. Licensed under the Apache License, Version 2.0. The upstream README and
`package.json` state the license. This repository has a [copy of its text](../../../tools/guardrails/data/LICENSE-APACHE-2.0.txt).
The files are used by tests only. They are not part of a NuGet package.

[PatchTests](../PatchTests.cs) runs 110 of the 112 cases, including two of the four that upstream marks as
disabled. The other two repeat the member `op`. The strict parser rejects such a patch, and
a separate test covers that. The test pins a SHA-256 digest of both files. To update them, replace both files with those of one upstream
commit, then change the commit in this file and the digests in the test.

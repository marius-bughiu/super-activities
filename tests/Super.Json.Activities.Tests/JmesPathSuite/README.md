# JMESPath test suite

The JSON files are unmodified copies of `tests/compliance` in
[jmespath/jmespath.py](https://github.com/jmespath/jmespath.py/tree/6ff419a8b171d055a9bfc6904605bceb8b7a80ef/tests/compliance)
at version 1.1.0, commit `6ff419a8b171d055a9bfc6904605bceb8b7a80ef` of 22 January 2026. That project is the
reference implementation of [JMESPath](https://jmespath.org/specification.html).

Copyright (c) 2013 Amazon.com, Inc. or its affiliates. Licensed under the MIT license. [LICENSE](LICENSE) is a
copy of the upstream file. The files are used by tests only. They are not part of a NuGet package.

[JmesPathTests](../JmesPathTests.cs) runs all 908 cases. 150 of them expect an error. The cases in
`benchmarks.json` have no expected result, so the test only checks that they run. The test pins a SHA-256 digest
of all files in the order of their names. To update them, replace every file with those of one upstream commit,
then change the commit in this file and the digest and the number of cases in the test.

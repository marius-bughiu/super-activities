# Public Suffix List

[update_psl.py](update_psl.py) refreshes the copy in
[M.Super.SecOps.Activities](../../src/Super.SecOps.Activities). It downloads the list from publicsuffix.org,
checks that it is complete and writes the version and commit into the third-party notices.

```sh
python3 -B tools/secops/update_psl.py
python3 -B tools/release-checks/notices.py --write   # after dotnet restore
dotnet test tests/Super.SecOps.Activities.Tests -c Release
```

Run it before each release of the package. Review the difference, because a removed ending changes what
**Extract IOCs** finds. Then update the date in the package changelog. The list changes almost daily, and its
maintainers ask for [at most one download a day](https://publicsuffix.org/list/).

`python3 -B -m unittest discover tools/secops` tests the checks without the network.

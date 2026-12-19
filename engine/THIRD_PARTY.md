# Third-party software (engine/)

Libraries come from NuGet only, under permissive licences, each pinned in `Directory.Packages.props`. A library is
added when the milestone that uses it starts, and its licence is re-checked then.

| Package | Version | Licence | Used for | Since |
|---|---|---|---|---|
| .NET 10 (runtime, NativeAOT, System.Text.Json) | 10.0 | MIT | everything | 1 |
| System.IO.Hashing (XxHash128) | 10.0.0 | MIT | content-hash cache keys | 1 |

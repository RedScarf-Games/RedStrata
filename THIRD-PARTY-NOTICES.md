# Third-party notices

RedStrata runtime assemblies currently have **no third-party dependencies**: they use only the
.NET base class library. This keeps the engine portable to NativeAOT targets (including consoles)
and simple to license.

| Component | Used by | License | Status |
| --- | --- | --- | --- |
| .NET runtime and base class library | everything | MIT | required |

Add an entry here before adding any package or native library. Only permissive licenses are allowed
(see decision 4 in [docs/01](docs/01-goals-and-decisions.md)). RedStrata itself is licensed under
Apache-2.0 (see [LICENSE](LICENSE)).

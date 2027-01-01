# Apple startup import regression tests

```sh
dotnet run --project tests/AppleStartup/AppleStartup.csproj -c Release
```

This dependency-free host test links the production `MainPage.OpenDocuments.cs`
file directly. Small native-URL and page-scheduler stand-ins let it exercise null
and empty launch options, URL filtering, pending batches, original URL retention,
and warm-open scheduling without an Apple workload or device.

It does not test UIKit, MAUI bindings, security-scoped file access, or actual
window creation. Validate the rebuilt IPA on an iPhone with both an ordinary icon
launch and cold/warm opens from Files before publishing it.

The project follows the repository's .NET 11 target. For the isolated host test
on a machine with only .NET 10, use `-p:HostTestTargetFramework=net10.0`. This does not
retarget or validate the iOS application itself.

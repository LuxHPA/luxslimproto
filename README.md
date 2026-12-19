# LuxSlimProto

The SlimProto codec of [Lux High Precision Audio](https://luxhpa.github.io): it decodes the frames a music server
sends to a Squeezebox-family player and encodes the frames the player sends back. LuxDSP uses it
to connect each Lux player to LMS, or to Roon through its Squeezebox support.

To download, install and use Lux, see [luxhpa.github.io](https://luxhpa.github.io).

## Build

The library depends only on the .NET runtime; `luxdsp` references it by relative path, so it is
cloned next to `luxdsp`. The build needs the .NET 10 SDK.

```sh
git clone https://github.com/LuxHPA/luxslimproto.git
dotnet build luxslimproto/LuxSlimProto.slnx -c Release
dotnet test luxslimproto/LuxSlimProto.slnx
```

## License

GPL-3.0-or-later, see [LICENSE](LICENSE).

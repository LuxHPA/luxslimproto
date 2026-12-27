# LuxSlimProto

The SlimProto codec of [Lux High Precision Audio](https://luxhpa.github.io): it decodes the frames a music server sends
to a Squeezebox player and encodes the player's replies. LuxDSP uses it to connect each Lux player to LMS, or to Roon
through Roon's Squeezebox support.

For downloads and the user guide, see [luxhpa.github.io](https://luxhpa.github.io).

## Build

`luxdsp` references the library by relative path, so clone this repository next to `luxdsp`. The build requires the .NET
10 SDK.

```sh
git clone https://github.com/LuxHPA/luxslimproto.git
dotnet build luxslimproto/LuxSlimProto.slnx -c Release
dotnet test luxslimproto/LuxSlimProto.slnx
```

## License

GPL-3.0-or-later, see [LICENSE](LICENSE).

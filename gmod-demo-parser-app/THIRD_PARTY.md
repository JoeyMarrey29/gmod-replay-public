# Third-party

This project is licensed under [GPL-3.0](LICENSE). It is a modified version of [gmod-demo-parser](https://github.com/mgsmeris/gmod-demo-parser) by mgsmeris. The components below keep their own licenses. All are compatible with GPLv3; they are not relicensed.

## Concentus

Opus decoder for Steam voice → WAV.

- NuGet: [Concentus](https://www.nuget.org/packages/Concentus) 2.2.2
- https://github.com/lostromb/concentus
- BSD 3-Clause

## MoonSharp

Lua interpreter, used to run a recording's own Lua and export its registries.

- NuGet: [MoonSharp](https://www.nuget.org/packages/MoonSharp) 2.0.0
- https://www.moonsharp.org
- BSD 3-Clause

## LZMA SDK (C# decoder)

Decompresses LZMA payloads found in demos (Lua userdata).

- `src/GmodDemo.Cli/LzmaSdk/`
- https://www.7-zip.org/sdk.html
- Public domain (Igor Pavlov / 7-Zip)

xUnit and friends are test-only.

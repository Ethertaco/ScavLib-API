# NVorbis 0.10.5

The C# files and LICENSE come from NVorbis v0.10.5, commit
`519d4e2aae7d6a4d5bab552ec5c1e517e9c78855`. [Upstream repository](https://github.com/NVorbis/NVorbis)

SLA builds these sources against .NET Standard 2.1 so the decoder can use Unity's
runtime APIs. The private assembly is named `ScavLib.Audio.Vorbis` and ships as a
compressed resource of the optional audio module.

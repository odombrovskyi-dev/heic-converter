# HEIC Converter

A small Windows app that converts HEIC/HEIF photos to PNG, TIFF or JPG.

- Drag and drop photos or folders
- Converts up to four photos at once
- Selectable compression (PNG, TIFF) or quality (JPG)
- Optional output folder (empty: next to each original)
- Never overwrites existing files when converting
- Optional: adds date, location and description from Google Takeout JSON files during conversion
- Can also add them to existing photos and videos in a folder (originals kept as `name_original`)
- The metadata features need [ExifTool](https://exiftool.org): `winget install -e --id OliverBetz.ExifTool`
- PNG and TIFF add no further quality loss; 10-bit sources are saved as 16-bit PNG
- Not carried over: HDR gain map, Live Photo video

## Build

Needs the .NET 8 SDK.

    dotnet publish -c Release --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o out

Image decoding is done by [Magick.NET](https://github.com/dlemstra/Magick.NET).

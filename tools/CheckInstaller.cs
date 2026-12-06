#:property PublishAot=false

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("The Slog MSI is built on Windows. WiX 6 on Linux stops with WIX0000, then WIX0389 and WIX0027, because it rewrites directory names and file paths with backslashes.");
    Console.Error.WriteLine("Fix: on Windows x64, from the repository root, with WiX 6.0.2 (`dotnet tool install wix --version 6.0.2`):");
    Console.Error.WriteLine("dotnet publish src/KeyFlow -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o dist/slog-win-x64");
    Console.Error.WriteLine("wix build installer/Slog.wxs -arch x64 -d ProjectRoot=%CD% -d PublishDir=%CD%\\dist\\slog-win-x64 -o dist/Slog-Setup-x64.msi");
    return 2;
}

Console.WriteLine("On Windows, run the wix build command from the README after dotnet publish.");
return 0;

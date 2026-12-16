param([string] $OutFile = (Join-Path $PSScriptRoot 'dist\Nota.exe'))

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or -not [Environment]::Is64BitProcess) {
    throw 'Build Nota using 64-bit PowerShell on Windows.'
}

$OutFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
$sourceFolder = Join-Path $PSScriptRoot 'src\Nota'
$frameworkFolder = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $frameworkFolder 'csc.exe'
$metadataFolder = Join-Path $env:windir 'System32\WinMetadata'
$facadeFolder = Join-Path $env:windir 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime'

if (!(Test-Path -LiteralPath $compiler -PathType Leaf) -or
    !(Test-Path -LiteralPath $facadeFolder -PathType Container) -or
    !(Test-Path -LiteralPath $metadataFolder -PathType Container)) {
    throw 'The .NET Framework compiler, runtime facade, and Windows Runtime metadata are required.'
}

$runtimeFacade = Get-ChildItem -LiteralPath $facadeFolder -Recurse -Filter System.Runtime.dll -File |
    Select-Object -First 1 -ExpandProperty FullName
$metadata = @(Get-ChildItem -LiteralPath $metadataFolder -Filter '*.winmd' -File | Select-Object -ExpandProperty FullName)
if (!$runtimeFacade -or !$metadata) {
    throw 'Could not find System.Runtime.dll or Windows Runtime metadata files.'
}

$assemblies = @(
    'WPF\WindowsBase.dll'
    'WPF\PresentationCore.dll'
    'WPF\PresentationFramework.dll'
    'System.Xaml.dll'
    'Accessibility.dll'
    'System.Drawing.dll'
    'System.Windows.Forms.dll'
    'System.Runtime.InteropServices.WindowsRuntime.dll'
) | ForEach-Object { Join-Path $frameworkFolder $_ }
$references = ($assemblies + $runtimeFacade + $metadata) | ForEach-Object { '/reference:' + $_ }
$sources = Get-ChildItem -LiteralPath $sourceFolder -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
$options = @(
    '/nologo', '/utf8output', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001'
    "/out:$OutFile"
    "/win32icon:$sourceFolder\Nota.ico"
    "/win32manifest:$sourceFolder\Nota.manifest"
    "/resource:$sourceFolder\Nota.ico,Nota.Icon.ico"
    "/resource:$sourceFolder\Dakir.png,Nota.Dakir.png"
    "/resource:$sourceFolder\DakirLight.png,Nota.DakirLight.png"
    "/resource:$sourceFolder\Player.xaml,Nota.Player.xaml"
)

[void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $OutFile))
& $compiler @options @references @sources
if ($LASTEXITCODE -ne 0) { throw "The C# compiler exited with code $LASTEXITCODE." }
Write-Output "Built $OutFile"

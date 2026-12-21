param(
    [string]$Path = (Join-Path $PSScriptRoot '..\dist\Nota.exe'),
    [switch]$CheckTray
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Path).Path)
$flags = [Reflection.BindingFlags]'Instance,NonPublic,Public'
function Invoke-NotaMethod($target, $name, [object[]]$parameters) {
    $target.GetType().GetMethod($name, $flags).Invoke($target, $parameters)
}
function Read-NotaField($target, $name) {
    $target.GetType().GetField($name, $flags).GetValue($target)
}
function Test-NotaCondition($ok, $description) {
    if (!$ok) { throw $description }
}
function Invoke-NotaClick($name) {
    $control = $window.FindName($name)
    Test-NotaCondition $control.IsEnabled "Disabled $name"
    $control.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    $window.UpdateLayout()
}

# Only the Electron main window is eligible while hidden. A visible
# Music window always takes priority over a hidden one.
$sourceType = $assembly.GetType('Nota.WindowsSource')
$classify = $sourceType.GetMethod('ClassifyWindow', [Reflection.BindingFlags]'Static,NonPublic')
$tray = $classify.Invoke($null, @($false, $false, 'Chrome_WidgetWin_1'))
$minimized = $classify.Invoke($null, @($true, $true, $null))
$open = $classify.Invoke($null, @($true, $false, $null))
Test-NotaCondition ($tray.ToString() -eq 'Tray') 'Missing tray player'
Test-NotaCondition ($open -gt $minimized -and $minimized -gt $tray) 'Incorrect Music window priority'
foreach ($helper in 'Electron_NotifyIconHostWindow','Chrome_WidgetWin_0','IME','') {
    $kind = $classify.Invoke($null, @($false, $false, $helper))
    Test-NotaCondition ($kind.ToString() -eq 'Unknown') "Hidden helper mistaken for player: $helper"
}

# A minimized Electron app can publish only an empty document.
# No live player or account is touched by these synthetic trees.
Add-Type -ReferencedAssemblies System.Windows.Forms,System.Drawing,Accessibility -TypeDefinition @'
using System.Windows.Forms;
public sealed class NotaTestNode : AccessibleObject
{
    readonly AccessibleRole role;
    readonly string label;
    readonly AccessibleObject[] children;
    public NotaTestNode(AccessibleRole role, string label, params AccessibleObject[] children)
    {
        this.role = role;
        this.label = label;
        this.children = children;
    }
    public override AccessibleRole Role { get { return role; } }
    public override string Name { get { return label; } }
    public override int GetChildCount() { return children.Length; }
    public override AccessibleObject GetChild(int index) { return children[index]; }
}
'@
$controls = $assembly.GetType('Nota.MusicControls')
$scan = $controls.GetMethod('Scan', [Reflection.BindingFlags]'Static,NonPublic')
$emptyDoc = [NotaTestNode]::new('Document', '')
$root = [NotaTestNode]::new('Pane', '', $emptyDoc)
$panel = $scan.Invoke($null, @($root, 0, 220))
Test-NotaCondition ([object]::ReferenceEquals((Read-NotaField $panel EmptyDocument), $emptyDoc)) 'Missing empty document'
$timeSlider = [NotaTestNode]::new('Slider', 'Manage time code')
$volumeSlider = [NotaTestNode]::new('Slider', 'Manage volume')
$likeButton = [NotaTestNode]::new('PushButton', 'Like')
$loadedDoc = [NotaTestNode]::new('Document', '', $timeSlider, $volumeSlider, $likeButton)
$panel = $scan.Invoke($null, @($loadedDoc, 0, 220))
Test-NotaCondition ($null -eq (Read-NotaField $panel EmptyDocument)) 'Loaded document treated as empty'
Test-NotaCondition ([object]::ReferenceEquals((Read-NotaField $panel Volume), $volumeSlider)) 'Missing volume after load'
Test-NotaCondition ([object]::ReferenceEquals((Read-NotaField $panel Like), $likeButton)) 'Missing favorite after load'

# Opt in only with a track loaded and Music already hidden in the tray.
# Read the live panel without issuing any volume or favorite commands.
if ($CheckTray) {
    $static = [Reflection.BindingFlags]'Static,NonPublic'
    $musicWindow = $sourceType.GetMethod('FindWindow', $static).Invoke($null, @())
    Test-NotaCondition ($musicWindow -ne [IntPtr]::Zero) 'Tray player not found'
    $visible = $sourceType.GetMethod('IsWindowVisible', $static)
    Test-NotaCondition (!$visible.Invoke($null, @($musicWindow))) 'Hide Music in the tray before testing'
    Test-NotaCondition ($sourceType.GetMethod('IsMinimizedOrHidden', $static).Invoke($null, @($musicWindow))) 'Tray player ignored'
    $reader = [Activator]::CreateInstance($controls, $true)
    for ($attempt = 0; $attempt -lt 10; $attempt++) {
        $task = Invoke-NotaMethod $reader UpdateAsync @($musicWindow, $null, $false, $null, ($attempt -eq 0))
        $snapshot = $task.GetAwaiter().GetResult()
        $traySound = Read-NotaField $snapshot Sound
        $trayLiked = Read-NotaField $snapshot Liked
        if ($null -ne $traySound -and $null -ne $trayLiked) { break }
        Start-Sleep -Milliseconds 500
    }
    Test-NotaCondition ($null -ne $traySound -and $null -ne $trayLiked) 'Tray controls unavailable'
    Test-NotaCondition (!$visible.Invoke($null, @($musicWindow))) 'Reading controls revealed Music'
}

$axis = [Activator]::CreateInstance($assembly.GetType('Nota.WindowsSource+SnapAxis'), $true)
foreach ($pair in @(@(12,12), @(10,0), @(-20,0), @(-22,-22), @(788,788), @(795,800), @(820,800), @(822,822))) {
    $actual = Invoke-NotaMethod $axis Move @($pair[0], 0, 800, [double]1)
    Test-NotaCondition ($actual -eq $pair[1]) "Snap at $($pair[0])"
}
Invoke-NotaMethod $axis Reset
foreach ($pair in @(@(-3830,-3840), @(-3800,-3840), @(-3796,-3796))) {
    $actual = Invoke-NotaMethod $axis Move @($pair[0], -3840, -580, [double]2)
    Test-NotaCondition ($actual -eq $pair[1]) 'Negative origin / 200% DPI'
}

$app = [Windows.Application]::new()
$app.ShutdownMode = 'OnExplicitShutdown'
$controller = $assembly.GetType('Nota.Controller').GetConstructors($flags)[0].Invoke(@($app, $true, $false))
try {
    $view = Read-NotaField $controller view
    $window = Read-NotaField $view Window
    $window.UpdateLayout()
    $artist = $window.FindName('Artist').Text
    Test-NotaCondition ($artist -and $window.FindName('CompactDetail').Text -eq $artist) 'Missing compact artist'
    $centers = foreach ($name in 'CompactPrevious','CompactPlay','CompactNext','CompactFavorite','CompactVolumeIcon','Expand') {
        $element = $window.FindName($name)
        $element.TranslatePoint([Windows.Point]::new(0, $element.ActualHeight / 2), $window).Y
    }
    $range = $centers | Measure-Object -Minimum -Maximum
    Test-NotaCondition (($range.Maximum - $range.Minimum) -le 1) 'Compact controls out of alignment'
    # Simulate the first real snapshot, before any click in Nota.
    $track = [Activator]::CreateInstance($assembly.GetType('Nota.NowPlaying'), $true)
    $track.GetType().GetField('Title', $flags).SetValue($track, 'Already liked')
    $sound = Read-NotaField $controller sound
    if ($CheckTray) {
        Invoke-NotaMethod $view Render @($track, $traySound, $trayLiked, $false, $false, $true, $null, $null, $false)
        foreach ($name in 'CompactFavorite','Favorite','CompactVolumeButton','Mute','CompactVolume','Volume') {
            Test-NotaCondition ($window.FindName($name).IsEnabled) "Tray control disabled: $name"
        }
        Write-Output 'Passed live tray panel and both sets of controls.'
    }
    # Simulate incomplete Windows metadata interleaved with heart refreshes.
    $metadata = [Activator]::CreateInstance($assembly.GetType('Nota.Playback'), $true)
    $metadata.GetType().GetField('track',$flags).SetValue($metadata,$track)
    $track.GetType().GetField('Artist',$flags).SetValue($track,'Artist')
    $start = [DateTime]::UtcNow
    foreach ($badTitle in @($null, '', 'Название трека', 'Track title', 'Track name', 'Яндекс Музыка', 'Already liked')) {
        $allow = Invoke-NotaMethod $metadata AcceptMetadata @($badTitle, $null, $start)
        Test-NotaCondition (!$allow) "Transient title accepted: $badTitle"
        foreach ($pending in $true, $false) {
            $sample = Invoke-NotaMethod $metadata Read
            Invoke-NotaMethod $view Render @($sample, $sound, $true, $false, $false, $true, $null, $null, $pending)
            foreach ($name in 'TrackName','CompactTitle') {
                Test-NotaCondition ($window.FindName($name).Text -eq 'Already liked') "Title flicker: $name"
            }
        }
        Test-NotaCondition (Invoke-NotaMethod $metadata AcceptMetadata @('Already liked','Artist',$start.AddMilliseconds(250))) 'Title did not recover'
    }
    Test-NotaCondition (Invoke-NotaMethod $metadata AcceptMetadata @('Next song','Artist',$start)) 'Real track change delayed'
    Test-NotaCondition (!(Invoke-NotaMethod $metadata AcceptMetadata @('Название трека','Artist',$start))) 'Generic title flashed'
    Test-NotaCondition (Invoke-NotaMethod $metadata AcceptMetadata @('Название трека','Artist',$start.AddSeconds(2))) 'Real song with generic title rejected'
    $null = Invoke-NotaMethod $metadata AcceptMetadata @($null,$null,$start.AddSeconds(3))
    $null = Invoke-NotaMethod $metadata AcceptMetadata @($null,$null,$start.AddSeconds(5))
    Test-NotaCondition (!(Read-NotaField (Invoke-NotaMethod $metadata Read) Title)) 'Ended session retained old title'
    $metadata.Dispose()
    foreach ($mark in @($null, $true, $false, $true)) {
        Invoke-NotaMethod $view Render @($track, $sound, $mark, $false, $false, $true, $null, $null, $false)
        foreach ($name in 'CompactFavorite', 'Favorite') {
            $heart = $window.FindName($name)
            Test-NotaCondition ($heart.IsEnabled -eq ($null -ne $mark)) "Unknown favorite state: $name"
            Test-NotaCondition (($heart.Tag.Color.A -eq 255) -eq [bool]$mark) "Initial or external favorite: $name"
        }
    }
    foreach ($before in @($false, $true)) {
        Invoke-NotaMethod $view Render @($track, $sound, $before, $false, $false, $true, $null, $null, $true)
        foreach ($name in 'CompactFavorite', 'Favorite') {
            $heart = $window.FindName($name)
            Test-NotaCondition (!$heart.IsEnabled -and $heart.Tag.Color.A -eq 0) "Pending heart must be hollow: $name"
        }
    }

    # Empty samples during thumbnail decoding must not replace the artwork.
    $imageField = $track.GetType().GetField('Cover', $flags)
    $image = $window.FindName('BrandMark').Source
    $imageField.SetValue($track, $image)
    Invoke-NotaMethod $view Render @($track, $sound, $true, $false, $false, $true, $null, $null, $false)
    $imageField.SetValue($track, $null)
    Invoke-NotaMethod $view Render @($track, $sound, $true, $false, $false, $true, $null, $null, $false)
    foreach ($name in 'Cover', 'CompactCover') {
        Test-NotaCondition ($window.FindName($name).Background.ImageSource -eq $image) "Artwork blink: $name"
    }
    $view.GetType().GetField('missingArtSince', $flags).SetValue($view, [DateTime]::UtcNow.AddSeconds(-1))
    Invoke-NotaMethod $view Render @($track, $sound, $true, $false, $false, $true, $null, $null, $false)
    Test-NotaCondition ($window.FindName('Cover').Background -is [Windows.Media.DrawingBrush]) 'Missing art fallback'
    Invoke-NotaMethod $controller Draw
    $empty = $window.FindName('CompactFavorite').ToolTip
    Invoke-NotaClick CompactFavorite
    Invoke-NotaClick Expand
    Test-NotaCondition ($window.FindName('Favorite').ToolTip -ne $empty) 'Favorite not shared'
    $art = $window.FindName('Cover')
    $width = $art.ActualWidth
    $left = $window.FindName('TrackName').TranslatePoint([Windows.Point]::new(0,0), $window).X
    $imageField.SetValue($track, $image)
    Invoke-NotaMethod $view Render @($track, $sound, $true, $false, $false, $true, $null, $null, $false)
    $window.UpdateLayout()
    Test-NotaCondition ($width -gt 0 -and $art.ActualWidth -eq $width -and $art.ActualHeight -eq $width) 'Unstable cover size'
    Test-NotaCondition ($left -eq $window.FindName('TrackName').TranslatePoint([Windows.Point]::new(0,0), $window).X) 'Title shifted'
    Invoke-NotaMethod $controller Draw
    $selected = $window.FindName('Favorite').Tag
    Test-NotaCondition ($selected.Color.A -eq 255) 'Selected heart has no fill'
    Invoke-NotaClick Next
    Test-NotaCondition ($window.FindName('Favorite').ToolTip -eq $empty) 'Favorite leaked to next track'
    Test-NotaCondition ($window.FindName('Favorite').Tag.Color.A -eq 0) 'Next track heart still filled'
    Invoke-NotaClick Previous
    Invoke-NotaClick Favorite
    $theme = $window.FindName('Theme').ToolTip
    Invoke-NotaClick Theme
    Test-NotaCondition ($theme -ne $window.FindName('Theme').ToolTip) 'Theme unchanged'
    Test-NotaCondition ($null -ne $window.FindName('BrandMark').Source) 'Missing logo'
    $setPosition = $view.GetType().GetMethod('SetSliderFraction', [Reflection.BindingFlags]'Static,NonPublic')
    foreach ($name in 'Volume', 'CompactVolume') {
        $slider = $window.FindName($name)
        foreach ($sample in @(@(-0.2,0), @(0.2451,25), @(0.621,62), @(1.2,100), @(0.4,40))) {
            $setPosition.Invoke($null, @($slider, $sample[0], $false))
            Invoke-NotaMethod $controller Draw
            foreach ($label in 'VolumePercent', 'FullVolumePercent') {
                Test-NotaCondition ($window.FindName($label).Text -eq "$($sample[1])%") "Drag $name -> $label"
            }
        }
    }
    $sound = Read-NotaField $controller sound
    foreach ($field in 'SessionMuted','PlayerMuted') {
        $sound.GetType().GetField($field,$flags).SetValue($sound,$true)
        Invoke-NotaMethod $controller Draw
        foreach ($name in 'Volume', 'CompactVolume') {
            Test-NotaCondition ($window.FindName($name).Value -eq 0) "Muted slider $name"
        }
        foreach ($label in 'VolumePercent', 'FullVolumePercent') {
            Test-NotaCondition ($window.FindName($label).Text -eq '0%') "Muted $label"
        }
        $sound.GetType().GetField($field,$flags).SetValue($sound,$false)
    }
    Invoke-NotaMethod $controller Draw
    foreach ($name in 'VolumePercent', 'FullVolumePercent') {
        Test-NotaCondition ($window.FindName($name).Text -eq '40%') "Incorrect $name"
    }
    Invoke-NotaClick Mute
    Test-NotaCondition ($window.FindName('Volume').Value -eq 0) 'Mute'
    Invoke-NotaClick Mute
    Test-NotaCondition ($window.FindName('FullVolumePercent').Text -eq '40%') 'Unmute'
    foreach ($name in 'Seek', 'CompactSeek', 'Volume', 'CompactVolume') {
        $slider = $window.FindName($name)
        Test-NotaCondition ($null -ne $slider.FocusVisualStyle) "Missing focus style on $name"
        Test-NotaCondition ($null -eq $slider.Template.FindName('FocusRing', $slider)) "Persistent focus on $name"
    }
    Invoke-NotaClick Collapse
    Test-NotaCondition ($window.FindName('CompactFavorite').ToolTip -eq $empty) 'Favorite not cleared'
    Write-Output 'Passed tray detection, panel discovery, demo controls, title stability, pending hearts, artwork, layout, themes, volume, focus and snap checks.'
}
finally {
    $controller.Dispose()
    $app.Shutdown()
}

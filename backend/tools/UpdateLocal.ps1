# Upgrade an exported Lilt development copy without replacing its local paths or data.
[CmdletBinding()]
param([string]$Root = 'D:\Lilt', [switch]$SourceOnly,
      [ValidateSet('cpu','cu128')][string]$TaraDevice)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$base = '4c8ff022a18295417cbc2006cbab6fea0a96ca1e'
$mic = '3c22d67bb1427aed098dc6583b0acfd82146bf90'
$accuracy = 'ee0c3c3f8ce070eb7ac8d7027adc4212af8b78b4'
$warm = 'b44fb6d786c14e0c571c878e63dd7fc58ba85c01'
$mixed = 'd64b49b74a41a9b7745eeb15c77f71fb6782a808'
$layout = '7e55f18323e137a96a8eb3fb03b48d3bbd8c962b'
$turbo = '65da38064ee5be674acf28c3c4227a8e5724d2c0'
$revisions = @($base, $mic, $accuracy, $warm, $mixed, $layout, $turbo, 'd55ae3dcef0ae09d83b412a7c9f906955905aa0f', '35b992145c2a399478139e1ff911cc645344fa11', '515cf2b85babef010ef60e3d5e4d94d966a8c8f7', 'c59b52125186ab6dc43590c45d9f5e5bc7ba773b', '55e9ee9277da43a16322d926001512621593e7f8', '6496ec271aca94e0b3127df545d690e1de49a02b', '1ec8eea67a4c8293e2097c0f9961a3a4affaf3ca', '076c440a8a29fb1a22c75b983f6f6e03697f6f50', '1d7046b79667fc4fd99f374aea836510909b1418', '8915921df180163dd8bf6b74e29f6c3a8181fae5', '799910173f07ff21c46f083ded19c4e2e22af25f', '0a29bd73eee916b318bd154ff22f02992577b9d7', 'e8f5012613e21f90b93c61ee4ed1dba9c8b0182b', 'a4779bd232dbdb3fdf3f7696602725e664fc74b2', '994a3da3d3bee0fb256715750584d63040ae8e4d', 'e916887baab3b1fa9dd2dc9532c68b13eb81f96b', '64582fbc5bda28932285d8b0c29214865add7348', '908cb38f5a414ec190fd705f32d8cf4292e81f2c', '3553b3ed1a905f9663051f11f6f3001b0fe68e26', 'c3709fc14db95556a47c76cc1fa53d7c9b67acd6', 'd4d6bf8768dd6cb2c31744054760a018f429a06a', '9ee235c67e8f579e008f476a9f20b27826dee461', '8690e213d8d9f5d6d0b1a586df6149f5fa07e38b', '747d3d136e4e02fecd47c81d8dc6499428067cdd', '9931fd4cc2db5b363486f1712a079cb833317520', 'b93a53129df8c5e638a3ed8902b840f3b16b9521', '7d2acd22689df36527547a9820563103a2314d81', 'bfd9cb61e4d0a1b086748d46de6d98b6038f2a85', '4312b2c7bd87b18b0358073809bf49d348401809', 'b1cb82a22c8adfd4527c68c3fe1a432fd7a65d89', 'e303e25106b7be9747ed98ff38e8c84c375d03ff', 'e4f09462877d243a4ab574d3c523314d5b3bdedf')
$revisions += '370b82863263688aa4746830e4122a3a337a3f9d'
$revisions += '1934a71d3444441f72725c039460cc51e0acd917'
$revisions += 'fc7befb2294d8fea186cc3bdfabc2e4d2b815659'
$revisions += 'f111a5dfc76749892938caaabf06f4bb4cf63807'
$revisions += '73ca9c6f30446bf70e00c61938c38f9a3b3f2f68'
$revisions += '1375096293ae04b7cec58f1d9721f98ab3dbb9af'
$revisions += 'c719ea0a712d542289220f91d5fb1052803ac273'
$revisions += '7e6e5b259e0ecff6a8978464726a841974a6d2dc'
$revisions += '031967dc73725557d600aff2b4118f25cd4dfabf'
$revisions += '9f5b0ba62824e3a2ceee45cd33bacce7cdebc2fe'
$revisions += '664e2604310cf6cd13ca33652f3ed5d7c6728a85'
$revisions += '1a1bb7a1ae3577532a32a5cf795e3bf213fb2df4'
$revisions += '89fff746b24c9d35c423324bd4754a9738466e53'
$revisions += 'd6fa26d5fe9de6f7676ecbfa469a78a692623a97'
$files = @(
    'backend/src/App/GoalPlanning.cs',
    'backend/tests/Backend.Tests/GoalPlanningTests.cs',
    'backend/src/App/PublicWeb.cs',
    'backend/src/App/WebTasks.cs',
    'backend/tests/Backend.Tests/PublicWebTests.cs',
    'backend/src/App/InternshipSearch.cs',
    'backend/src/App/InternshipWorkflow.cs',
    'backend/tests/Backend.Tests/InternshipTests.cs',
    'backend/src/App/WebResearch.cs',
    'backend/src/App/InstalledApplications.cs',
    'backend/tests/Backend.Tests/AgentLoopTests.cs',
    'backend/src/App/OnlineModel.cs',
    'backend/src/App/OnlineAgent.cs',
    'backend/tests/Backend.Tests/OnlineAgentTests.cs',
    'backend/src/App/OfflineAssistant.cs',
    'backend/tests/Backend.Tests/OfflineAssistantTests.cs',
    'backend/src/App/LocalConversation.cs',
    'backend/src/App/LocalAgent.cs',
    'backend/src/App/AgentExecution.cs',
    'backend/src/App/AgentBrain.cs',
    'backend/tests/Backend.Tests/LocalAgentTests.cs',
    'backend/src/App/Windows.cs',
    'backend/src/App/Program.cs',
    'backend/src/App/NoteCoordinator.cs',
    'backend/src/App/OllamaNoteClient.cs',
    'backend/src/App/NoteValidator.cs',
    'backend/src/App/NoteStore.cs',
    'frontend/src/DesktopUI/Notes/NotePreview.xaml',
    'frontend/src/DesktopUI/Notes/NotePreview.xaml.cs',
    'backend/tests/Backend.Tests/OfflineNoteTests.cs',
    'backend/tools/InstallNotes.ps1',
    'backend/tools/TestOfflineNotes.ps1',
    'backend/tools/convert_notes.py',
    'backend/src/App/NotesRuntime.cs',
    'backend/src/App/YouTubePlayer.cs',
    'backend/tests/Backend.Tests/YouTubeTests.cs',
    'backend/src/App/ServiceActions.cs',
    'backend/src/App/JobApplication.cs',
    'backend/src/App/SpotifyPlayer.cs',
    'backend/tests/Backend.Tests/ServiceActionTests.cs',
    'backend/src/App/TaskChain.cs',
    'backend/tests/Backend.Tests/TaskChainTests.cs',
    'backend/src/App/AssistantMemory.cs',
    'backend/src/App/BrowserPages.cs',
    'backend/src/App/LocalPlanner.cs',
    'backend/src/App/AssistantFlow.cs',
    'backend/tests/Backend.Tests/AssistantFlowTests.cs',
    'backend/src/App/EditorProject.cs',
    'backend/tests/Backend.Tests/EditorTests.cs',
    'backend/src/App/BrowserSearch.cs',
    'backend/tests/Backend.Tests/MultiTaskTests.cs',
    'backend/src/App/DesktopApps.cs',
    'backend/src/App/NotepadDraft.cs',
    'backend/tests/Backend.Tests/AppCommandTests.cs',
    'backend/src/App/Calculation.cs',
    'backend/src/App/WindowsCalculator.cs',
    'backend/tests/Backend.Tests/CalculatorTests.cs',
    'backend/src/App/Automation.cs',
    'backend/src/App/CommandParser.cs',
    'backend/src/App/WindowControl.cs',
    'backend/tests/Backend.Tests/AutomationTests.cs',
    'backend/tests/Backend.Tests/DesktopFlow.cs',
    'frontend/src/DesktopUI/Workflows/RoutinesView.xaml',
    'frontend/src/DesktopUI/Views/MainView.xaml',
    'backend/src/App/AssistantActions.cs',
    'backend/src/App/LocalWriter.cs',
    'backend/src/App/assistant_worker.py',
    'backend/src/App/App.csproj',
    'backend/tools/InstallAssistant.ps1',
    'frontend/src/DesktopUI/Assistant/AssistantView.xaml',
    'frontend/src/DesktopUI/Assistant/AssistantView.xaml.cs',
    'backend/tests/Backend.Tests/AssistantTests.cs',
    'backend/src/Core/IntelligentDictation.cs',
    'backend/tests/Backend.Tests/IntelligentTests.cs',
    'frontend/src/DesktopUI/ViewModels/Presentation.cs',
    'frontend/src/DesktopUI/ViewModels/Shell.cs',
    'frontend/src/DesktopUI/Settings/SettingsView.xaml',
    'frontend/src/DesktopUI/Dictionary/EntriesView.xaml',
    'frontend/src/DesktopUI/History/HistoryView.xaml',
    'frontend/src/DesktopUI/History/HistoryView.xaml.cs',
    'backend/src/App/Host.cs',
    'backend/src/App/HinglishCheck.cs',
    'backend/src/App/LocalStore.cs',
    'backend/src/Contracts/Services.cs',
    'backend/src/Core/Dictation.cs',
    'backend/src/Core/Formatting.cs',
    'backend/src/Core/Models.cs',
    'backend/src/Speech/WindowsSpeech.cs',
    'backend/src/Speech/Tara.cs',
    'backend/src/Speech/tara_worker.py',
    'backend/src/Speech/Speech.csproj',
    'backend/tools/InstallTara.ps1',
    'backend/tests/fixtures/verify_tara_cuda.py',
    'backend/tests/Backend.Tests/TaraTests.cs',
    'backend/tests/Backend.Tests/Program.cs',
    'backend/tests/Backend.Tests/SpeechSample.cs',
    'backend/tests/Backend.Tests/MicrophoneTests.cs',
    'backend/tests/Backend.Tests/RecognitionTests.cs',
    'backend/tests/Backend.Tests/MultilingualTests.cs',
    'backend/tests/Backend.Tests/HinglishTests.cs',
    'backend/tests/Backend.Tests/HindiBench.cs'
)
if ($Root -eq $repo -or !(Test-Path -LiteralPath "$Root\backend\src\App\Program.cs" -PathType Leaf)) {
    throw 'Choose a separate Lilt development installation.'
}
if (!$SourceOnly) {
    if (!(Test-Path -LiteralPath "$Root\run.cmd" -PathType Leaf)) { throw 'The local Lilt launcher is missing.' }
    if (Get-Process -Name Lilt.Desktop -ErrorAction SilentlyContinue) { throw 'Quit Lilt from the tray first.' }
}
function Get-LiltSource([string]$Path) {
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        return [IO.File]::ReadAllText($Path).Replace([string][char]13, '').TrimEnd()
    }
}
$backup = Join-Path $Root ('.local\backup-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($backup)
foreach ($rev in $revisions) {
    $zip = Join-Path $backup "$rev.zip"
    git -C $repo archive --format=zip --output="$zip" $rev backend frontend/src/DesktopUI
    if ($LASTEXITCODE) { throw 'Missing reference version. Use a fresh clone with the previous commits.' }
    Expand-Archive -LiteralPath $zip -DestinationPath "$backup\$rev"
}
$changes = @()
foreach ($file in $files) {
    $current = Get-LiltSource "$Root\$file"
    $next = Get-LiltSource "$repo\$file"
    if (!$next) { throw "Missing update file $file" }
    if ($current -ceq $next) { continue }
    # A backend-only test export may have no presentation files yet.
    $known = $null -eq $current
    foreach ($rev in $revisions) {
        if ($current -ceq (Get-LiltSource "$backup\$rev\$file")) { $known = $true; break }
    }
    if (!$known) {
        throw "Found local edits in $file. No source was replaced."
    }
    if ($null -ne $current) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$backup\original\$file"))
        Copy-Item -LiteralPath "$Root\$file" -Destination "$backup\original\$file"
    }
    $changes += $file
}
if ($TaraDevice) {
    if ($SourceOnly) { throw 'Tara cannot be installed during a source-only update.' }
    $stage = Join-Path $Root '.local\tara-stage'
    $runtimeArgs = @{ ProfileDir = (Join-Path $Root '.local\profile'); Device = $TaraDevice }
    if (Test-Path -LiteralPath "$stage\model.safetensors" -PathType Leaf) {
        $runtimeArgs.Weights = "$stage\model.safetensors"
        $runtimeArgs.Assets = $stage
    } elseif (Test-Path -LiteralPath "$stage\model.part" -PathType Leaf) {
        throw 'The Tara model download is incomplete. Let the download finish before updating.'
    } else { $runtimeArgs.DownloadWeights = $true }
    & "$repo\backend\tools\InstallTara.ps1" @runtimeArgs
}
Write-Host "Backup folder $backup"
$applied = @()
Push-Location -LiteralPath $Root
try {
    foreach ($file in $changes) {
        $applied += $file
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$Root\$file"))
        Copy-Item -LiteralPath "$repo\$file" -Destination "$Root\$file" -Force
    }
    if (!$SourceOnly) {
        & .\run.cmd build
        if ($LASTEXITCODE) { throw 'Build failed.' }
    }
} catch {
    foreach ($file in $applied) {
        if (Test-Path -LiteralPath "$backup\original\$file") {
            Copy-Item -LiteralPath "$backup\original\$file" -Destination "$Root\$file" -Force
        } elseif ((Get-LiltSource "$Root\$file") -ceq (Get-LiltSource "$repo\$file")) {
            Remove-Item -LiteralPath "$Root\$file"
        }
    }
    throw
} finally { Pop-Location }
if (!$SourceOnly) {
    Push-Location -LiteralPath $Root
    try { & .\run.cmd } finally { Pop-Location }
}

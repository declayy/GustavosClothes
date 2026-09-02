param(
    [string]$Root = $null,
    [string]$AgentCommand = $env:GUSTAVOS_AGENT_COMMAND,
    [int]$Rounds = 50,
    [int]$StartRound = 1,
    [switch]$BuildAfterRound,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$scriptRoot = if ([string]::IsNullOrWhiteSpace($PSScriptRoot)) { Split-Path -LiteralPath $MyInvocation.MyCommand.Path -Parent } else { $PSScriptRoot }
if ([string]::IsNullOrWhiteSpace($Root)) { $Root = Split-Path $scriptRoot -Parent }
$statePath = Join-Path $Root 'Tools\autonomous-audit-state.json'
$logPath = Join-Path $Root 'Tools\autonomous-audit.log'
$project = Join-Path $Root 'GustavosClothes.App\GustavosClothes.App.csproj'
$prompt = @'
Gehe wie folgt vor.
Analysiere jeden einzelnen Button, jede Fenster, jede Leiste nach ihrem Nutzen, ihrer Logik, Umsetzung und Funktionsfähigkeit.
Gehe als echter User durch alle Workflows des Programms. Für jede Kategorie: überlege, was der Nutzer erreichen will, welche Informationen er sehen muss, welche nächste Aktion logisch ist und welche Zustände, Fehler, Abbrüche, Rückgängig-Möglichkeiten und Exporte fehlen.
Prüfe Archiv, Kleidung, Anprobe, Textur, Stickerei, Tattoo, Fahrzeuge, Flugzeuge, Boote, Waffen, MLO, Build, Export, Settings, Login, Projektworkflow und das Gesamtsystem.
Arbeite direkt im Repository. Stelle keine Fragen. Ändere nur konkrete, begründete Verbesserungen. Nach jeder Änderung: passende Diagnose, Build oder Test ausführen und Fehler reparieren.
Das Dashboard bleibt unverändert, außer eine Änderung ist für Routing oder globale Stabilität zwingend erforderlich.
Prüfe auch alle sichtbaren Buttons, Fenster, Leisten und XAML-Handler auf Sackgassen.
Arbeite in dieser Runde nur am nächsten offenen Bereich aus dem Arbeitsstatus. Speichere den Fortschritt. Fahre danach mit der nächsten Runde fort.
Gib keine Zwischenberichte aus.
'@

function Write-LoopLog([string]$Message) {
    $line = "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $Message"
    Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
    Write-Host $line
}

function Read-State {
    if (Test-Path $statePath) {
        return Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    }
    return [pscustomobject]@{
        status = 'running'
        nextRound = $StartRound
        completedRounds = @()
        currentArea = 'full workflow audit'
        lastBuild = $null
        lastResult = $null
    }
}

function Save-State($State) {
    $State | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $statePath -Encoding UTF8
}

function Invoke-AgentRound([int]$Round, $State) {
    $roundPrompt = @"
RUNDE $Round VON $Rounds

Arbeitsstatus:
$($State | ConvertTo-Json -Depth 8)

Vollständiger Auftrag:
$prompt

Repository:
$Root

Bearbeite diese Runde jetzt direkt. Wenn keine Änderung sinnvoll ist, führe trotzdem die passende Prüfung aus und markiere den Bereich als geprüft.
"@

    if ($DryRun) {
        Write-LoopLog "DryRun Runde $Round"
        return 0
    }

    if ([string]::IsNullOrWhiteSpace($AgentCommand)) {
        throw 'Kein AgentCommand gesetzt. Setze z. B. $env:GUSTAVOS_AGENT_COMMAND auf den externen Agent-Aufruf.'
    }

    $encodedPrompt = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($roundPrompt))
    $command = $AgentCommand.Replace('{ROOT}', $Root).Replace('{ROUND}', "$Round").Replace('{PROMPT_B64}', $encodedPrompt)
    Write-LoopLog "Starte Agent-Runde $Round"
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -Command $command
    return $LASTEXITCODE
}

$state = Read-State
$state | Add-Member -NotePropertyName currentRound -NotePropertyValue 0 -Force
$state | Add-Member -NotePropertyName lastBuild -NotePropertyValue $null -Force
$state | Add-Member -NotePropertyName lastResult -NotePropertyValue $null -Force
$endRound = $StartRound + $Rounds - 1
if ($state.nextRound -gt $StartRound) { $StartRound = [int]$state.nextRound; $endRound = $StartRound + $Rounds - 1 }

for ($round = $StartRound; $round -le $endRound; $round++) {
    $state.currentRound = $round
    $state.status = 'running'
    Save-State $state

    try {
        $exitCode = Invoke-AgentRound $round $state
        if ($exitCode -ne 0) { throw "Agent beendet mit ExitCode $exitCode" }

        if ($BuildAfterRound -and -not $DryRun) {
            Write-LoopLog "Build nach Runde $round"
            & dotnet build $project -c Release --no-restore -v:minimal
            if ($LASTEXITCODE -ne 0) { throw 'Build fehlgeschlagen' }
            $state.lastBuild = 'success'
        }

        $state.completedRounds = @($state.completedRounds) + $round
        $state.nextRound = $round + 1
        $state.lastResult = 'success'
        Save-State $state
        Write-LoopLog "Runde $round abgeschlossen"
    }
    catch {
        $state.status = 'blocked'
        $state.lastResult = $_.Exception.Message
        Save-State $state
        Write-LoopLog "STOP: $($_.Exception.Message)"
        exit 1
    }
}

$state.status = 'completed'
$state.nextRound = $endRound + 1
Save-State $state
Write-LoopLog "Alle $Rounds Runden abgeschlossen"

# Erzeugt aus de.md und en.md die Beschreibung eines GitHub-Releases, immer im gleichen Aufbau.
# Aufruf: .\New-ReleaseText.ps1 -Version 1.2 [-Out Datei]   (ohne -Out nur Ausgabe)
param([Parameter(Mandatory)][string]$Version, [string]$Out)

function Get-Notes([string]$lang) {
    $found = $false; $lines = @()
    foreach ($line in [IO.File]::ReadAllLines((Join-Path $PSScriptRoot "$lang.md"))) {
        if ($line -match '^# ([\d.]+)') { $found = $Matches[1] -eq $Version; continue }
        if (-not $found) { continue }
        if ($line -match '^> (.+)$') { $lines += "**$($Matches[1])**" }
        elseif ($line -match '^## (.+?)\s*(<!--.*-->)?$') { $lines += '', "### $($Matches[1])" }
        else { $lines += $line }
    }
    if (-not $lines) { throw "Version $Version fehlt in $lang.md" }
    $lines -join "`n"
}

# Bilder aus docs\v<Version>, falls vorhanden (<Sprache>-clean.png, <Sprache>-tweaks.png)
function Get-Images([string]$lang, [string]$clean, [string]$tweaks) {
    $out = ""
    foreach ($i in @(@('clean', $clean), @('tweaks', $tweaks))) {
        $rel = "docs/v$Version/$lang-$($i[0]).png"
        if (Test-Path (Join-Path (Split-Path $PSScriptRoot) $rel)) {
            $url = "https://raw.githubusercontent.com/gitAvelton/WindowsCleaner/master/$rel"
            $out += "<a href=`"$url`"><img src=`"$url`" alt=`"$($i[1])`" width=`"49%`"></a> "
        }
    }
    if ($out) { "`n`n<p>$($out.Trim())</p>" }   # nebeneinander, Klick öffnet die Originalgröße
}

$issues = 'https://github.com/gitAvelton/WindowsCleaner/issues/new'
$text = @"
**Sprache wählen / Choose your language**

<details>
<summary><b>Deutsch</b></summary>

## Neu in Version $Version

$(Get-Notes 'de')$(Get-Images 'de' 'Bereinigen' 'Anpassungen')

---

## Installation & Download

**Voraussetzungen:** Windows 11 (64 Bit), keine Adminrechte zur Installation nötig. Unter Windows 10 nicht getestet.

1. Unten bei **Assets** die Datei ``WindowsCleaner-Setup.exe`` herunterladen
2. Datei starten und den Anweisungen folgen

Neue Versionen erkennt das Programm danach automatisch und bietet sie dir zum Installieren an.

**Hinweis zur Windows-Warnung:** Die Setup-Datei ist nicht digital signiert und wird noch selten heruntergeladen. Deshalb können Browser und Windows davor warnen:

- **Beim Herunterladen (Microsoft Edge):** In der Download-Liste neben der Datei auf **…** und **Beibehalten** klicken. Im nächsten Fenster den Pfeil neben **Löschen** öffnen und **Trotzdem beibehalten** wählen.
- **Beim Starten:** Falls „Der Computer wurde durch Windows geschützt“ erscheint, auf **Weitere Informationen** und dann auf **Trotzdem ausführen** klicken.

---

## Fehler & Feedback

Du hast einen Fehler gefunden, eine Idee oder Feedback? [Schreib es gerne hier auf GitHub]($issues).

</details>

<details>
<summary><b>English</b></summary>

## What's new in version $Version

$(Get-Notes 'en')$(Get-Images 'en' 'Clean' 'Tweaks')

---

## Installation & Download

**Requirements:** Windows 11 (64-bit), no administrator rights needed for installation. Not tested on Windows 10.

1. Download ``WindowsCleaner-Setup.exe`` under **Assets** below
2. Run the file and follow the instructions

After that, the program detects new versions automatically and offers to install them.

**About the Windows warning:** The setup file is not digitally signed and is not downloaded often yet. Your browser and Windows may therefore warn you about it:

- **When downloading (Microsoft Edge):** In the downloads list, click **…** next to the file and then **Keep**. In the next window, open the arrow next to **Delete** and choose **Keep anyway**.
- **When starting:** If “Windows protected your PC” appears, click **More info** and then **Run anyway**.

---

## Bugs & Feedback

Found a bug, or have an idea or feedback? [Feel free to post it here on GitHub]($issues).

</details>
"@ -replace "`r`n", "`n"
if ($Out) { [IO.File]::WriteAllText($Out, $text, (New-Object Text.UTF8Encoding($false))) } else { $text }

# RaceMenu Avalon - Zero-Scripting Mod Pack Creator (Windows PowerShell + WinForms)
# Double-click RaceMenuPackCreator.cmd to launch. No dependencies required!

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.Windows.Forms.Application]::EnableVisualStyles()

$bgDark   = [System.Drawing.Color]::FromArgb(18, 18, 20)
$bgPanel  = [System.Drawing.Color]::FromArgb(28, 28, 31)
$bgInput  = [System.Drawing.Color]::FromArgb(38, 38, 42)
$fgMain   = [System.Drawing.Color]::FromArgb(232, 226, 214)
$fgMuted  = [System.Drawing.Color]::FromArgb(150, 143, 132)
$accent   = [System.Drawing.Color]::FromArgb(215, 204, 184)
$btnBg    = [System.Drawing.Color]::FromArgb(46, 45, 43)

$categories = [ordered]@{
    "Hair (.obj / .bundle)"        = @{ Folder = "Hairs";         Filter = "3D Mesh / Bundle|*.obj;*.bundle;*.unity3d|All|*.*"; IsMesh = $true }
    "Beard (.obj / .bundle)"       = @{ Folder = "Beards";        Filter = "3D Mesh / Bundle|*.obj;*.bundle;*.unity3d|All|*.*"; IsMesh = $true }
    "Face Overlay / Makeup / Scar" = @{ Folder = "Overlays\Face"; Filter = "Images|*.png;*.jpg;*.jpeg;*.tga|All|*.*"; IsMesh = $false }
    "Body Overlay"                 = @{ Folder = "Overlays\Body"; Filter = "Images|*.png;*.jpg;*.jpeg;*.tga|All|*.*"; IsMesh = $false }
    "Eye Texture"                  = @{ Folder = "Eyes";          Filter = "Images|*.png;*.jpg;*.jpeg;*.tga|All|*.*"; IsMesh = $false }
    "Eyebrow Texture"              = @{ Folder = "Eyebrows";      Filter = "Images|*.png;*.jpg;*.jpeg;*.tga|All|*.*"; IsMesh = $false }
    "Face Tattoo"                  = @{ Folder = "FaceTattoos";   Filter = "Images|*.png;*.jpg;*.jpeg;*.tga|All|*.*"; IsMesh = $false }
    "Body Tattoo"                  = @{ Folder = "BodyTattoos";   Filter = "Images|*.png;*.jpg;*.jpeg;*.tga|All|*.*"; IsMesh = $false }
    "Face Skin"                    = @{ Folder = "FaceSkins";     Filter = "Images|*.png;*.jpg;*.jpeg;*.tga|All|*.*"; IsMesh = $false }
    "Body Skin"                    = @{ Folder = "BodySkins";     Filter = "Images|*.png;*.jpg;*.jpeg;*.tga|All|*.*"; IsMesh = $false }
}

function Detect-GamePacksDir {
    $candidates = @(
        "C:\Program Files (x86)\Steam\steamapps\common\Tainted Grail The Fall of Avalon\BepInEx\plugins\RacemenuAvalon\Packs",
        "D:\SteamLibrary\steamapps\common\Tainted Grail The Fall of Avalon\BepInEx\plugins\RacemenuAvalon\Packs",
        "E:\SteamLibrary\steamapps\common\Tainted Grail The Fall of Avalon\BepInEx\plugins\RacemenuAvalon\Packs"
    )
    foreach ($c in $candidates) {
        $parent = Split-Path $c -Parent
        if (Test-Path $parent) { return $c }
    }
    return $candidates[0]
}

# ---------------------------------------------------------------------------------------------
# Pure helpers (no UI) - pack.json field formatting must match the plugin's PackItemMeta exactly
# ---------------------------------------------------------------------------------------------
$script:HelperSuffixes = @("_normal", "_n", "_nrm", "_thumb", "_preview", "_icon", "_mask", "_roughness", "_metallic", "_alpha", "_root", "_id", "_flow")

function Get-SafeAssetBase([string]$display, [string]$fallbackFile) {
    $safe = ($display -replace '[^a-zA-Z0-9_\- ]', '').Trim().Replace(' ', '_')
    if ([string]::IsNullOrWhiteSpace($safe)) { $safe = [System.IO.Path]::GetFileNameWithoutExtension($fallbackFile) }
    # A name ending like a companion suffix (e.g. "Red_Mask") would be mistaken for a helper texture
    foreach ($h in $script:HelperSuffixes) {
        if ($safe.ToLowerInvariant().EndsWith($h)) { $safe = "${safe}_asset"; break }
    }
    return $safe
}

# "0, 0.01, -0.002" -> @(0.0, 0.01, -0.002); "" -> $null; a single number -> that number (scale only)
function ConvertTo-MetaVector([string]$text, [bool]$allowScalar) {
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $parts = @($text.Trim() -split '[,;\s]+' | Where-Object { $_ -ne '' })
    $vals = @()
    foreach ($p in $parts) {
        $v = 0.0
        if (-not [double]::TryParse($p, [System.Globalization.NumberStyles]::Float, $inv, [ref]$v)) { throw "'$text' is not a list of numbers (use a dot as decimal separator)." }
        $vals += $v
    }
    if ($vals.Count -eq 1 -and $allowScalar) { return $vals[0] }
    if ($vals.Count -ne 3) { throw "'$text' needs exactly 3 numbers: x, y, z." }
    return ,$vals
}

function New-PackItemMeta($item) {
    $meta = [ordered]@{
        displayName = $item.Display
        gender      = $item.Gender
    }
    if ($item.IsMesh) {
        if ($item.AutoFit -eq "On")  { $meta.autoFit = $true }
        if ($item.AutoFit -eq "Off") { $meta.autoFit = $false }
        if ($null -ne $item.Offset)   { $meta.offset = $item.Offset }
        if ($null -ne $item.Rotation) { $meta.rotation = $item.Rotation }
        if ($null -ne $item.Scale)    { $meta.scale = $item.Scale }
    }
    if ($item.MaskMode -and $item.MaskMode -ne "auto") { $meta.maskMode = $item.MaskMode }
    if ($item.Tint -eq "Tinted by Eye Color") { $meta.tintable = $true }
    if ($item.Tint -eq "Keep texture colours") { $meta.tintable = $false }
    return $meta
}

$script:PackItems = New-Object System.Collections.ArrayList

$form = New-Object System.Windows.Forms.Form
$form.Text = "RaceMenu Avalon - Mod Pack Creator"
$form.Size = New-Object System.Drawing.Size(780, 716)
$form.StartPosition = "CenterScreen"
$form.BackColor = $bgDark
$form.ForeColor = $fgMain
$form.FormBorderStyle = "FixedDialog"
$form.MaximizeBox = $false
$form.Font = New-Object System.Drawing.Font("Segoe UI", 9.5)

function Make-Label($text, $x, $y, $w, $color = $fgMain, $bold = $false) {
    $l = New-Object System.Windows.Forms.Label
    $l.Text = $text
    $l.Location = New-Object System.Drawing.Point($x, $y)
    $l.Size = New-Object System.Drawing.Size($w, 20)
    $l.ForeColor = $color
    if ($bold) { $l.Font = New-Object System.Drawing.Font("Segoe UI", 9.5, [System.Drawing.FontStyle]::Bold) }
    $form.Controls.Add($l)
    return $l
}

function Make-TextBox($text, $x, $y, $w) {
    $tb = New-Object System.Windows.Forms.TextBox
    $tb.Text = $text
    $tb.Location = New-Object System.Drawing.Point($x, $y)
    $tb.Size = New-Object System.Drawing.Size($w, 24)
    $tb.BackColor = $bgInput
    $tb.ForeColor = $fgMain
    $tb.BorderStyle = "FixedSingle"
    $form.Controls.Add($tb)
    return $tb
}

function Make-Button($text, $x, $y, $w, $h = 28) {
    $b = New-Object System.Windows.Forms.Button
    $b.Text = $text
    $b.Location = New-Object System.Drawing.Point($x, $y)
    $b.Size = New-Object System.Drawing.Size($w, $h)
    $b.BackColor = $btnBg
    $b.ForeColor = $fgMain
    $b.FlatStyle = "Flat"
    $b.FlatAppearance.BorderColor = $fgMuted
    $form.Controls.Add($b)
    return $b
}

# Header
$hdr = Make-Label "RACEMENU AVALON  |  MOD PACK CREATOR (ZERO SCRIPTING)" 16 12 720 $accent $true
$sub = Make-Label "Package custom Hairs, Beards, Overlays, Eyes, Tattoos & Skins for instant plug-and-play in Character Creator." 16 32 740 $fgMuted

# Pack metadata row
Make-Label "Pack Name:" 16 62 90 $fgMuted | Out-Null
$txtPackName = Make-TextBox "MyCustomPack" 105 60 220
Make-Label "Author:" 340 62 60 $fgMuted | Out-Null
$txtAuthor = Make-TextBox $env:USERNAME 405 60 175
Make-Label "Version:" 595 62 60 $fgMuted | Out-Null
$txtVersion = Make-TextBox "1.0.0" 655 60 95

# Add item section
Make-Label "ADD ASSET TO PACK (BROWSE OR DRAG & DROP FILE ONTO MAIN FILE BOX)" 16 98 700 $accent $true | Out-Null

Make-Label "Category:" 16 124 90 $fgMuted | Out-Null
$cmbCategory = New-Object System.Windows.Forms.ComboBox
$cmbCategory.Location = New-Object System.Drawing.Point(105, 122)
$cmbCategory.Size = New-Object System.Drawing.Size(220, 24)
$cmbCategory.DropDownStyle = "DropDownList"
$cmbCategory.BackColor = $bgInput
$cmbCategory.ForeColor = $fgMain
foreach ($k in $categories.Keys) { [void]$cmbCategory.Items.Add($k) }
$cmbCategory.SelectedIndex = 0
$form.Controls.Add($cmbCategory)

Make-Label "Gender:" 340 124 60 $fgMuted | Out-Null
$cmbGender = New-Object System.Windows.Forms.ComboBox
$cmbGender.Location = New-Object System.Drawing.Point(405, 122)
$cmbGender.Size = New-Object System.Drawing.Size(130, 24)
$cmbGender.DropDownStyle = "DropDownList"
$cmbGender.BackColor = $bgInput
$cmbGender.ForeColor = $fgMain
@("Any", "Male", "Female") | ForEach-Object { [void]$cmbGender.Items.Add($_) }
$cmbGender.SelectedIndex = 0
$form.Controls.Add($cmbGender)

Make-Label "Name:" 545 124 50 $fgMuted | Out-Null
$txtDisplay = Make-TextBox "" 595 122 155

Make-Label "Main File:" 16 156 90 $fgMuted | Out-Null
$txtMainFile = Make-TextBox "" 105 154 440
$txtMainFile.AllowDrop = $true
$btnBrowseMain = Make-Button "Browse..." 552 153 90 25

Make-Label "Preview PNG:" 16 188 90 $fgMuted | Out-Null
$txtPreview = Make-TextBox "" 105 186 440
$btnBrowsePrev = Make-Button "Optional..." 552 185 90 25

Make-Label "Diffuse/Normal:" 16 220 90 $fgMuted | Out-Null
$txtCompanion = Make-TextBox "" 105 218 440
$btnBrowseComp = Make-Button "Optional..." 552 217 90 25

Make-Label "Alpha/Mask:" 16 252 90 $fgMuted | Out-Null
$txtCompanion2 = Make-TextBox "" 105 250 440
$btnBrowseComp2 = Make-Button "Optional..." 552 249 90 25

# Placement (hairs / beards) - written to pack.json only when changed from the defaults
Make-Label "Auto-fit:" 16 284 90 $fgMuted | Out-Null
$cmbAutoFit = New-Object System.Windows.Forms.ComboBox
$cmbAutoFit.Location = New-Object System.Drawing.Point(105, 282)
$cmbAutoFit.Size = New-Object System.Drawing.Size(90, 24)
$cmbAutoFit.DropDownStyle = "DropDownList"
$cmbAutoFit.BackColor = $bgInput
$cmbAutoFit.ForeColor = $fgMain
@("Default", "On", "Off") | ForEach-Object { [void]$cmbAutoFit.Items.Add($_) }
$cmbAutoFit.SelectedIndex = 0
$form.Controls.Add($cmbAutoFit)
Make-Label "Offset m:" 205 284 62 $fgMuted | Out-Null
$txtOffset = Make-TextBox "" 268 282 110
Make-Label "Rotation:" 386 284 60 $fgMuted | Out-Null
$txtRotation = Make-TextBox "" 448 282 110
Make-Label "Scale:" 566 284 40 $fgMuted | Out-Null
$txtScale = Make-TextBox "" 608 282 142

# Texture options
Make-Label "Mask mode:" 16 316 90 $fgMuted | Out-Null
$cmbMaskMode = New-Object System.Windows.Forms.ComboBox
$cmbMaskMode.Location = New-Object System.Drawing.Point(105, 314)
$cmbMaskMode.Size = New-Object System.Drawing.Size(120, 24)
$cmbMaskMode.DropDownStyle = "DropDownList"
$cmbMaskMode.BackColor = $bgInput
$cmbMaskMode.ForeColor = $fgMain
@("auto", "alpha", "luminance", "inverse", "channels", "background", "packed") | ForEach-Object { [void]$cmbMaskMode.Items.Add($_) }
$cmbMaskMode.SelectedIndex = 0
$form.Controls.Add($cmbMaskMode)
Make-Label "Eye tint:" 240 316 60 $fgMuted | Out-Null
$cmbTint = New-Object System.Windows.Forms.ComboBox
$cmbTint.Location = New-Object System.Drawing.Point(302, 314)
$cmbTint.Size = New-Object System.Drawing.Size(170, 24)
$cmbTint.DropDownStyle = "DropDownList"
$cmbTint.BackColor = $bgInput
$cmbTint.ForeColor = $fgMain
@("Auto", "Tinted by Eye Color", "Keep texture colours") | ForEach-Object { [void]$cmbTint.Items.Add($_) }
$cmbTint.SelectedIndex = 0
$form.Controls.Add($cmbTint)
$lblHint = Make-Label "Offset/Rotation: x, y, z (m / degrees). Scale: 1.05 or x, y, z." 482 316 270 $fgMuted

# Live thumbnail preview box
$picPreview = New-Object System.Windows.Forms.PictureBox
$picPreview.Location = New-Object System.Drawing.Point(654, 154)
$picPreview.Size = New-Object System.Drawing.Size(96, 96)
$picPreview.BackColor = $bgPanel
$picPreview.BorderStyle = "FixedSingle"
$picPreview.SizeMode = "Zoom"
$form.Controls.Add($picPreview)

$btnAdd = Make-Button "+ Add Asset to Pack" 105 348 190 30
$btnAdd.BackColor = [System.Drawing.Color]::FromArgb(62, 60, 56)

$btnRemove = Make-Button "Remove Selected" 305 348 140 30

# Asset list
Make-Label "PACK CONTENTS" 16 390 300 $accent $true | Out-Null
$listBox = New-Object System.Windows.Forms.ListBox
$listBox.Location = New-Object System.Drawing.Point(16, 412)
$listBox.Size = New-Object System.Drawing.Size(734, 175)
$listBox.BackColor = $bgPanel
$listBox.ForeColor = $fgMain
$listBox.BorderStyle = "FixedSingle"
$form.Controls.Add($listBox)

# Game Packs folder row
Make-Label "Game Packs Dir:" 16 600 105 $fgMuted | Out-Null
$txtGameDir = Make-TextBox (Detect-GamePacksDir) 125 598 530
$btnBrowseGame = Make-Button "Folder..." 662 597 88 25

# Bottom action buttons
$btnInstall = Make-Button "Install to Game Folder" 16 636 230 34
$btnInstall.BackColor = [System.Drawing.Color]::FromArgb(56, 74, 58)
$btnExportZip = Make-Button "Export Nexus-Ready .ZIP" 258 636 230 34
$btnExportZip.BackColor = [System.Drawing.Color]::FromArgb(56, 66, 82)
$lblStatus = Make-Label "Ready. Add 1 or more assets, then Install or Export .ZIP." 500 643 260 $fgMuted

function Update-PreviewImage($path) {
    if ($picPreview.Image) { $picPreview.Image.Dispose(); $picPreview.Image = $null }
    if ($path -and (Test-Path $path) -and ($path -match '\.(png|jpg|jpeg|bmp)$')) {
        try {
            $bytes = [System.IO.File]::ReadAllBytes($path)
            $ms = New-Object System.IO.MemoryStream(,$bytes)
            $picPreview.Image = [System.Drawing.Image]::FromStream($ms)
        } catch {}
    }
}

$txtMainFile.Add_DragEnter({
    if ($_.Data.GetDataPresent([System.Windows.Forms.DataFormats]::FileDrop)) { $_.Effect = "Copy" }
})
$txtMainFile.Add_DragDrop({
    $files = $_.Data.GetData([System.Windows.Forms.DataFormats]::FileDrop)
    if ($files.Length -gt 0) {
        $txtMainFile.Text = $files[0]
        if ([string]::IsNullOrWhiteSpace($txtDisplay.Text)) {
            $txtDisplay.Text = ([System.IO.Path]::GetFileNameWithoutExtension($files[0])).Replace("_", " ")
        }
        if ([string]::IsNullOrWhiteSpace($txtPreview.Text)) { Update-PreviewImage $files[0] }
    }
})

$btnBrowseMain.Add_Click({
    $dlg = New-Object System.Windows.Forms.OpenFileDialog
    $dlg.Filter = $categories[$cmbCategory.SelectedItem].Filter
    if ($dlg.ShowDialog() -eq "OK") {
        $txtMainFile.Text = $dlg.FileName
        if ([string]::IsNullOrWhiteSpace($txtDisplay.Text)) {
            $txtDisplay.Text = ([System.IO.Path]::GetFileNameWithoutExtension($dlg.FileName)).Replace("_", " ")
        }
        if ([string]::IsNullOrWhiteSpace($txtPreview.Text)) { Update-PreviewImage $dlg.FileName }
    }
})

$btnBrowsePrev.Add_Click({
    $dlg = New-Object System.Windows.Forms.OpenFileDialog
    $dlg.Filter = "Preview Image|*.png;*.jpg;*.jpeg|All|*.*"
    if ($dlg.ShowDialog() -eq "OK") {
        $txtPreview.Text = $dlg.FileName
        Update-PreviewImage $dlg.FileName
    }
})

$btnBrowseComp.Add_Click({
    $dlg = New-Object System.Windows.Forms.OpenFileDialog
    $dlg.Filter = "Texture Image|*.png;*.jpg;*.jpeg;*.tga|All|*.*"
    if ($dlg.ShowDialog() -eq "OK") { $txtCompanion.Text = $dlg.FileName }
})

$btnBrowseComp2.Add_Click({
    $dlg = New-Object System.Windows.Forms.OpenFileDialog
    $dlg.Filter = "Texture Image|*.png;*.jpg;*.jpeg;*.tga|All|*.*"
    if ($dlg.ShowDialog() -eq "OK") { $txtCompanion2.Text = $dlg.FileName }
})

$btnBrowseGame.Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = "Select BepInEx\plugins\RacemenuAvalon\Packs folder"
    if ($dlg.ShowDialog() -eq "OK") { $txtGameDir.Text = $dlg.SelectedPath }
})

$btnAdd.Add_Click({
    $main = $txtMainFile.Text.Trim()
    if (-not (Test-Path $main)) {
        [System.Windows.Forms.MessageBox]::Show("Please select a valid Main File first.", "Missing File") | Out-Null
        return
    }
    $catName = [string]$cmbCategory.SelectedItem
    $catInfo = $categories[$catName]
    $disp = $txtDisplay.Text.Trim()
    if ([string]::IsNullOrWhiteSpace($disp)) { $disp = ([System.IO.Path]::GetFileNameWithoutExtension($main)).Replace("_", " ") }

    try {
        $offset = ConvertTo-MetaVector $txtOffset.Text $false
        $rotation = ConvertTo-MetaVector $txtRotation.Text $false
        $scale = ConvertTo-MetaVector $txtScale.Text $true
    } catch {
        [System.Windows.Forms.MessageBox]::Show($_.Exception.Message, "Placement") | Out-Null
        return
    }

    $item = [PSCustomObject]@{
        Category   = $catName
        Folder     = $catInfo.Folder
        IsMesh     = $catInfo.IsMesh
        Gender     = [string]$cmbGender.SelectedItem
        Display    = $disp
        MainFile   = $main
        Preview    = $txtPreview.Text.Trim()
        Companion  = $txtCompanion.Text.Trim()
        Companion2 = $txtCompanion2.Text.Trim()
        AutoFit    = [string]$cmbAutoFit.SelectedItem
        Offset     = $offset
        Rotation   = $rotation
        Scale      = $scale
        MaskMode   = $(if ($catInfo.Folder -match 'Tattoos|Overlays') { [string]$cmbMaskMode.SelectedItem } else { "auto" })
        Tint       = $(if ($catInfo.Folder -eq 'Eyes') { [string]$cmbTint.SelectedItem } else { "Auto" })
    }
    [void]$script:PackItems.Add($item)
    [void]$listBox.Items.Add("[$($item.Category) | $($item.Gender)]  $($item.Display)  <-  $([System.IO.Path]::GetFileName($main))")
    $txtMainFile.Text = ""
    $txtDisplay.Text = ""
    $txtPreview.Text = ""
    $txtCompanion.Text = ""
    $txtCompanion2.Text = ""
    $txtOffset.Text = ""
    $txtRotation.Text = ""
    $txtScale.Text = ""
    $cmbAutoFit.SelectedIndex = 0
    $cmbMaskMode.SelectedIndex = 0
    $cmbTint.SelectedIndex = 0
    Update-PreviewImage ""
    $lblStatus.Text = "Added '$disp' ($($script:PackItems.Count) total)."
})

$btnRemove.Add_Click({
    $idx = $listBox.SelectedIndex
    if ($idx -ge 0) {
        $script:PackItems.RemoveAt($idx)
        $listBox.Items.RemoveAt($idx)
        $lblStatus.Text = "Removed item ($($script:PackItems.Count) remaining)."
    }
})

function Build-PackDirectory($destPackRoot) {
    if ($script:PackItems.Count -eq 0) {
        [System.Windows.Forms.MessageBox]::Show("Add at least one asset to the pack first.", "Empty Pack") | Out-Null
        return $false
    }
    New-Item -ItemType Directory -Force -Path $destPackRoot | Out-Null
    $manifestItems = @{}

    foreach ($it in $script:PackItems) {
        $sub = $it.Folder
        if ($it.Gender -eq "Male" -or $it.Gender -eq "Female") {
            $sub = Join-Path $sub $it.Gender
        }
        $targetDir = Join-Path $destPackRoot $sub
        New-Item -ItemType Directory -Force -Path $targetDir | Out-Null

        $ext = [System.IO.Path]::GetExtension($it.MainFile)
        $safeBase = Get-SafeAssetBase $it.Display $it.MainFile
        $destFileName = "$safeBase$ext"
        Copy-Item -LiteralPath $it.MainFile -Destination (Join-Path $targetDir $destFileName) -Force

        $meta = New-PackItemMeta $it

        if ($it.Preview -and (Test-Path $it.Preview)) {
            $pExt = [System.IO.Path]::GetExtension($it.Preview)
            $pName = "${safeBase}_thumb$pExt"
            Copy-Item -LiteralPath $it.Preview -Destination (Join-Path $targetDir $pName) -Force
            $meta.preview = $pName
        }

        if ($it.Companion -and (Test-Path $it.Companion)) {
            $cExt = [System.IO.Path]::GetExtension($it.Companion)
            if ($it.IsMesh) {
                # Hair / beard diffuse (strand texture) sits next to the mesh with the same name
                $cName = "$safeBase$cExt"
                Copy-Item -LiteralPath $it.Companion -Destination (Join-Path $targetDir $cName) -Force
                $meta.diffuse = $cName
            } else {
                $cName = "${safeBase}_normal$cExt"
                Copy-Item -LiteralPath $it.Companion -Destination (Join-Path $targetDir $cName) -Force
                $meta.normal = $cName
            }
        }

        if ($it.Companion2 -and (Test-Path $it.Companion2)) {
            $aExt = [System.IO.Path]::GetExtension($it.Companion2)
            if ($it.IsMesh) {
                # Hair / beard opacity (white = strand, black = gap)
                $aName = "${safeBase}_alpha$aExt"
                Copy-Item -LiteralPath $it.Companion2 -Destination (Join-Path $targetDir $aName) -Force
                $meta.alpha = $aName
            } elseif ($it.Folder -match 'Skins') {
                # Skin mask map (_MaskMap, same channel layout as the game's skin masks)
                $aName = "${safeBase}_mask$aExt"
                Copy-Item -LiteralPath $it.Companion2 -Destination (Join-Path $targetDir $aName) -Force
                $meta.mask = $aName
            }
        }

        $manifestItems[$destFileName] = $meta
    }

    $manifest = [ordered]@{
        name          = $txtPackName.Text.Trim()
        author        = $txtAuthor.Text.Trim()
        version       = $txtVersion.Text.Trim()
        defaultGender = "Any"
        items         = $manifestItems
    }
    $json = $manifest | ConvertTo-Json -Depth 8
    [System.IO.File]::WriteAllText((Join-Path $destPackRoot "pack.json"), $json, [System.Text.Encoding]::UTF8)
    return $true
}

$btnInstall.Add_Click({
    $safePack = ($txtPackName.Text.Trim() -replace '[^a-zA-Z0-9_\- ]', '').Trim()
    if ([string]::IsNullOrWhiteSpace($safePack)) { $safePack = "MyCustomPack" }
    $dest = Join-Path $txtGameDir.Text.Trim() $safePack
    if (Build-PackDirectory $dest) {
        $lblStatus.Text = "Installed to Packs\$safePack!"
        [System.Windows.Forms.MessageBox]::Show("Installed pack to:`n$dest`n`nOpen Character Creator (or click 'Rescan Mod Assets' in Presets -> RaceMenu Options) to use it immediately!", "Pack Installed") | Out-Null
    }
})

$btnExportZip.Add_Click({
    $safePack = ($txtPackName.Text.Trim() -replace '[^a-zA-Z0-9_\- ]', '').Trim()
    if ([string]::IsNullOrWhiteSpace($safePack)) { $safePack = "MyCustomPack" }
    $dlg = New-Object System.Windows.Forms.SaveFileDialog
    $dlg.Filter = "Nexus Mod Archive (*.zip)|*.zip"
    $dlg.FileName = "${safePack}_RaceMenuAvalon.zip"
    if ($dlg.ShowDialog() -ne "OK") { return }

    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("RMA_Pack_" + [Guid]::NewGuid().ToString("N"))
    try {
        $packDir = Join-Path $tmp "BepInEx\plugins\RacemenuAvalon\Packs\$safePack"
        if (-not (Build-PackDirectory $packDir)) { return }
        if (Test-Path $dlg.FileName) { Remove-Item -LiteralPath $dlg.FileName -Force }
        [System.IO.Compression.ZipFile]::CreateFromDirectory($tmp, $dlg.FileName)
        $lblStatus.Text = "Exported Nexus .ZIP!"
        [System.Windows.Forms.MessageBox]::Show("Exported Nexus-ready archive:`n$($dlg.FileName)`n`nVortex / MO2 / manual users can drop this directly into their game folder!", "Export Complete") | Out-Null
    } finally {
        if (Test-Path $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    }
})

[void]$form.ShowDialog()

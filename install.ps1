# Installs or updates Americas Launcher on Windows, for your user and without administrator rights:
#
#   irm https://raw.githubusercontent.com/FabioPlunser/AmericasLauncher-linux/main/install.ps1 | iex
#
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'   # the progress bar makes Windows PowerShell's downloads very slow
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $repo = 'FabioPlunser/AmericasLauncher-linux'
    $target = Join-Path $env:LOCALAPPDATA 'Programs\AmericasLauncher'
    $exe = Join-Path $target 'AmericasLauncher.exe'
    if (Get-Process AmericasLauncher -ErrorAction SilentlyContinue) { throw 'Close Americas Launcher first.' }

    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -UseBasicParsing
    $tag = $release.tag_name
    $file = "AmericasLauncher-$tag-win-x64.zip"
    $asset = $release.assets | Where-Object name -eq $file
    if (-not $asset) { throw "Release $tag has no $file." }

    $work = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid())
    New-Item -ItemType Directory $work | Out-Null
    try {
        Write-Host "Downloading $file"
        $zip = Join-Path $work $file
        Invoke-WebRequest $asset.browser_download_url -OutFile $zip -UseBasicParsing
        $sums = Join-Path $work 'SHA256SUMS'
        Invoke-WebRequest "https://github.com/$repo/releases/download/$tag/SHA256SUMS" -OutFile $sums -UseBasicParsing
        $wanted = (Get-Content $sums | Where-Object { $_.EndsWith("  $file") }) -split ' ' | Select-Object -First 1
        if (-not $wanted -or (Get-FileHash $zip -Algorithm SHA256).Hash -ne $wanted) { throw "$file does not match its checksum. Nothing was installed." }

        New-Item -ItemType Directory $target -Force | Out-Null
        Expand-Archive $zip $target -Force
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Americas Launcher.lnk'))
        $link.TargetPath = $exe
        $link.WorkingDirectory = $target
        $link.Save()
    }
    finally { Remove-Item $work -Recurse -Force }
    Write-Host "Installed Americas Launcher $tag in $target. Start it from the Start menu. It updates itself."
}

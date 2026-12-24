using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ZZZManager.Core;

/// <summary>
/// Applies a staged update after the app exits. Windows locks the running executable and loaded
/// DLLs, so a small hidden PowerShell helper waits for this process to close, unpacks the
/// verified release zip over the app folder (existing settings and diagnostics are kept because
/// they are not part of the package) and starts the new executable.
/// </summary>
public static class AppUpdateInstaller
{
    public const string HelperFileName = "apply-update.ps1";

    public static string HelperPath => Path.Combine(AppUpdatePackage.UpdatesDirectory, HelperFileName);

    public static void Launch(string zipPath, string installDirectory, int processId)
    {
        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException("The downloaded update package is missing.", zipPath);
        }

        Directory.CreateDirectory(AppUpdatePackage.UpdatesDirectory);
        File.WriteAllText(HelperPath, HelperScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var powershell = Path.Combine(
            Environment.SystemDirectory,
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        if (!File.Exists(powershell))
        {
            powershell = "powershell.exe";
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = powershell,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = installDirectory
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-WindowStyle");
        startInfo.ArgumentList.Add("Hidden");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(HelperPath);
        startInfo.ArgumentList.Add("-ProcessId");
        startInfo.ArgumentList.Add(processId.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-ZipPath");
        startInfo.ArgumentList.Add(zipPath);
        startInfo.ArgumentList.Add("-InstallDir");
        startInfo.ArgumentList.Add(installDirectory);
        startInfo.ArgumentList.Add("-ExeName");
        startInfo.ArgumentList.Add("ZZZManager.exe");

        var process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("The update helper could not be started.");
        }
    }

    private const string HelperScript = """
param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [Parameter(Mandatory = $true)][string]$ZipPath,
    [Parameter(Mandatory = $true)][string]$InstallDir,
    [Parameter(Mandatory = $true)][string]$ExeName
)

$ErrorActionPreference = 'Stop'
$logDir = Join-Path $InstallDir 'Data\updates'
$logPath = Join-Path $logDir 'update.log'

function Write-UpdateLog([string]$Message) {
    try {
        New-Item -ItemType Directory -Force -Path $logDir | Out-Null
        Add-Content -LiteralPath $logPath -Value ("[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message)
    } catch {
    }
}

$exePath = Join-Path $InstallDir $ExeName
try {
    Write-UpdateLog ("Update helper started for process " + $ProcessId)
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Process -Id $ProcessId -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
        Start-Sleep -Milliseconds 300
    }
    Start-Sleep -Milliseconds 800

    $staging = Join-Path ([IO.Path]::GetTempPath()) ("ZZZManager-update-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    try {
        Expand-Archive -LiteralPath $ZipPath -DestinationPath $staging -Force
        $sourceDir = $staging
        if (-not (Test-Path -LiteralPath (Join-Path $sourceDir $ExeName))) {
            $candidate = Get-ChildItem -LiteralPath $staging -Recurse -Filter $ExeName -File -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($null -ne $candidate) {
                $sourceDir = $candidate.DirectoryName
            }
        }
        if (-not (Test-Path -LiteralPath (Join-Path $sourceDir $ExeName))) {
            throw "The update zip does not contain $ExeName."
        }

        Copy-Item -Path (Join-Path $sourceDir '*') -Destination $InstallDir -Recurse -Force
        Remove-Item -LiteralPath $ZipPath -Force -ErrorAction SilentlyContinue
        Write-UpdateLog ("Update files copied from " + $sourceDir)
    } finally {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
} catch {
    Write-UpdateLog ("Update failed: " + $_.Exception.Message)
} finally {
    if (Test-Path -LiteralPath $exePath) {
        Start-Process -FilePath $exePath -WorkingDirectory $InstallDir
    }
}
""";
}

#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Image,
    [Parameter(Mandatory)][string]$Spec,
    [Parameter(Mandatory)][string]$OutFile
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'This renderer requires Windows and PowerShell 7.4+.' }
$refs = @(
    'System.Drawing.Common', 'System.Drawing.Primitives', 'System.ComponentModel.Primitives',
    'System.Text.Json', 'System.Text.Encodings.Web', 'System.Security.Cryptography',
    'System.Memory', 'System.Collections', 'System.Linq', 'System.Numerics.Vectors'
)
$refs += Get-ChildItem -LiteralPath $PSHOME -Filter 'System.Private.Windows.*.dll' | Select-Object -ExpandProperty FullName
if (-not ('ScreenshotAnnotate.Renderer' -as [type])) {
    Add-Type -Path @("$PSScriptRoot/Renderer.cs", "$PSScriptRoot/Layout.cs") -ReferencedAssemblies $refs
}
try {
    [ScreenshotAnnotate.Renderer]::Run(
        (Resolve-Path -LiteralPath $Image).ProviderPath,
        (Resolve-Path -LiteralPath $Spec).ProviderPath,
        $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
    )
} catch {
    throw $_.Exception.GetBaseException().Message
}

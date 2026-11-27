# Compila o PrintTexto.exe usando o compilador C# que ja vem no Windows (nao precisa instalar nada).
# Uso: clique com o botao direito > Executar com o PowerShell, ou rode:  powershell -ExecutionPolicy Bypass -File compilar.ps1
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wm = 'C:\Windows\System32\WinMetadata'

& "$fw\csc.exe" /nologo /target:winexe /optimize /out:PrintTexto.exe /win32icon:PrintTexto.ico /resource:PrintTexto.ico,PrintTexto.ico `
  /r:"$fw\System.Runtime.dll" /r:"$fw\System.Runtime.WindowsRuntime.dll" `
  /r:"$wm\Windows.Foundation.winmd" /r:"$wm\Windows.Media.winmd" /r:"$wm\Windows.Graphics.winmd" /r:"$wm\Windows.Storage.winmd" /r:"$wm\Windows.Globalization.winmd" `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Security.dll /r:System.Web.Extensions.dll `
  PrintTexto.cs Ocr.cs Atualizador.cs

if ($LASTEXITCODE -eq 0) {
  $v = [Reflection.AssemblyName]::GetAssemblyName((Resolve-Path .\PrintTexto.exe)).Version
  Write-Host ("OK: PrintTexto.exe versao {0}.{1}.{2}" -f $v.Major, $v.Minor, $v.Build) -ForegroundColor Green
  Write-Host ("Publique no GitHub com a tag v{0}.{1}.{2}" -f $v.Major, $v.Minor, $v.Build)
} else {
  Write-Host "Erro na compilacao" -ForegroundColor Red
}

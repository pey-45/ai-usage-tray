# Análisis de calidad con un SonarQube local: pruebas con cobertura (líneas y ramas), análisis y resumen.
# Requisitos: SonarQube en http://localhost:9000, token de análisis en ~/.sonar-token y las herramientas
# globales dotnet-sonarscanner y coverlet.console. Termina con error si no se cumplen los objetivos.
param(
    [string]$HostUrl = "http://localhost:9000",
    [string]$TokenFile = "$env:USERPROFILE\.sonar-token",
    [double]$MinimumCoverage = 80
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$project = "ai-usage-tray"
$output = Join-Path $root "artifacts\sonar"
$coverage = Join-Path $output "coverage.opencover.xml"
$testsDirectory = Join-Path $root "tests\bin\Release\net10.0-windows10.0.17763.0"
$tests = Join-Path $testsDirectory "CodexUsageSource.Tests.dll"
# Se ejecuta el .exe: las pruebas se relanzan a sí mismas (Environment.ProcessPath) como procesos falsos.
$testsExe = Join-Path $testsDirectory "CodexUsageSource.Tests.exe"

function Invoke-Checked([scriptblock]$command, [string]$step) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$step falló (código $LASTEXITCODE)." }
}

if (-not (Test-Path $TokenFile)) { throw "No existe $TokenFile con el token de análisis." }
# El token solo se pasa a las herramientas; nunca se muestra.
$token = (Get-Content $TokenFile -Raw).Trim()
$headers = @{ Authorization = "Bearer $token" }
New-Item -ItemType Directory -Force $output | Out-Null

Push-Location $root
try {
    Invoke-Checked { dotnet build tests/CodexUsageSource.Tests.csproj -c Release -nologo -v quiet } "Compilar las pruebas"
    # coverlet no siempre propaga el fallo de las pruebas, así que primero se pasan solas.
    Invoke-Checked { & $testsExe } "Pruebas"
    Invoke-Checked {
        coverlet $tests --target $testsExe --include "[UsageTray]*" --format opencover --output $coverage
    } "Pruebas con cobertura"

    Invoke-Checked {
        dotnet sonarscanner begin /k:$project /n:"AI Usage Tray" /d:sonar.host.url=$HostUrl /d:sonar.token=$token `
            /d:sonar.cs.opencover.reportsPaths=$coverage /d:sonar.exclusions="artifacts/**,installer/**,tests/**" `
            /d:sonar.qualitygate.wait=true
    } "Inicio del análisis"
    Invoke-Checked { dotnet build UsageTray.csproj -c Release --no-incremental -nologo -v quiet } "Compilar la app"
    # Si falla la puerta de calidad, end termina con error, pero el resumen de abajo dice el motivo.
    dotnet sonarscanner end /d:sonar.token=$token
    $gateFailed = $LASTEXITCODE -ne 0
}
finally { Pop-Location }

$metrics = "coverage,line_coverage,branch_coverage,bugs,vulnerabilities,code_smells,security_hotspots,duplicated_lines_density,ncloc"
$measures = @{}
(Invoke-RestMethod "$HostUrl/api/measures/component?component=$project&metricKeys=$metrics" -Headers $headers).component.measures |
    ForEach-Object { $measures[$_.metric] = [double]$_.value }
$measures.GetEnumerator() | Sort-Object Name | Format-Table Name, Value -AutoSize | Out-Host

$issues = (Invoke-RestMethod "$HostUrl/api/issues/search?componentKeys=$project&resolved=false&ps=500" -Headers $headers).issues
$issues | ForEach-Object {
    "{0,-13} {1,-9} {2}:{3}  {4}" -f $_.type, $_.severity, ($_.component -replace "^${project}:", ""), $_.line, $_.message
} | Out-Host

$failures = @()
if ($measures.coverage -lt $MinimumCoverage) { $failures += "cobertura $($measures.coverage) % < $MinimumCoverage %" }
if ($measures.branch_coverage -lt $MinimumCoverage) { $failures += "cobertura de condiciones $($measures.branch_coverage) % < $MinimumCoverage %" }
if ($issues.Count -gt 0) { $failures += "$($issues.Count) problemas abiertos" }
if ($gateFailed) { $failures += "puerta de calidad no superada" }
if ($measures.security_hotspots -gt 0) { $failures += "$($measures.security_hotspots) puntos de seguridad sin revisar" }
if ($failures.Count -gt 0) { throw "Objetivos no cumplidos: $($failures -join '; ')." }
"Objetivos cumplidos: cobertura >= $MinimumCoverage %, sin problemas ni puntos de seguridad."

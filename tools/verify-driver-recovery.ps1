#Requires -Version 5.1
# Проверка на тестовой Windows. В систему ничего не записывает. Создаёт только новый файл снимка.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Before','Compare','AfterCancel','AfterRemoval')][string]$Mode,
    [Parameter(Mandatory)][string]$Snapshot,
    [string[]]$RemovedPackage = @()
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (![Environment]::Is64BitProcess) { throw 'Запустите 64-разрядный PowerShell.' }
if (($Mode -eq 'AfterRemoval') -ne ($RemovedPackage.Count -gt 0)) {
    throw 'Укажите ожидаемые пакеты в RemovedPackage только для режима AfterRemoval.'
}
$file = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Snapshot)
if ($Mode -ne 'Before') {
    $previous = Get-Content -LiteralPath $file -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($previous.Format -ne 1 -or $previous.Computer -ne [Environment]::MachineName) {
        throw 'Нужен снимок с этой тестовой машины.'
    }
}

function Read-MachineValue([string]$Path, [string]$Name) {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($Path)
    if ($null -eq $key) { return $null }
    try { return $key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    finally { $key.Dispose() }
}

Add-Type -AssemblyName System.Windows.Forms
if ([System.Windows.Forms.SystemInformation]::BootMode -ne 'Normal') {
    throw 'Сейчас Windows работает в безопасном режиме.'
}
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
$admin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($admin) {
    $boot = & (Join-Path ([Environment]::SystemDirectory) 'bcdedit.exe') /enum '{current}'
    if ($LASTEXITCODE -ne 0 -or !($boot -match '\{current\}\s*$') -or ($boot -match '^\s*safeboot(\s|$)')) {
        throw 'Не удалось подтвердить обычную загрузку Windows при следующем запуске.'
    }
} elseif ($Mode -in 'AfterCancel','AfterRemoval') {
    throw 'Для проверки следующей загрузки после испытания нужны права администратора.'
} else {
    Write-Warning 'Без прав администратора проверен только текущий режим. Параметры следующей загрузки не проверены.'
}
foreach ($name in @('PendingDriverRemoval','PendingDriverRemovalPlan')) {
    if ($null -ne (Read-MachineValue 'SOFTWARE\Kalibr' $name)) { throw "Осталась отметка Калибра $name." }
}
if ($null -ne (Read-MachineValue 'SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' '*KalibrDriverRemoval')) {
    throw 'Остался запуск удаления при следующем входе.'
}
$os = Get-CimInstance Win32_OperatingSystem
$started = $os.LastBootUpTime.ToUniversalTime().Ticks.ToString()
if ($Mode -in 'AfterCancel','AfterRemoval' -and [long]$started -le [long]$previous.Started) {
    throw 'После снимка не подтверждён новый запуск Windows.'
}

$raw = & (Join-Path ([Environment]::SystemDirectory) 'pnputil.exe') /enum-drivers /format xml
if ($LASTEXITCODE -ne 0) { throw 'Не удалось прочитать список пакетов драйверов.' }
$xml = [xml]($raw -join [Environment]::NewLine)
if ($xml.DocumentElement.LocalName -ne 'PnpUtil') { throw 'Неизвестный формат списка пакетов.' }
$packages = @($xml.SelectNodes('/PnpUtil/Driver') | ForEach-Object {
    if ($_.DriverName -notmatch '^oem[0-9]+\.inf$' -or !$_.OriginalName -or !$_.ClassName -or !$_.DriverVersion) {
        throw 'Неполная запись о пакете драйвера.'
    }
    "$($_.DriverName)|$($_.ClassName)|$($_.OriginalName)|$($_.ProviderName)|$($_.DriverVersion)"
} | Sort-Object)
$peripherals = @(Get-CimInstance Win32_PnPEntity | Where-Object {
    $_.Present -and ($_.PNPClass -in @('Bluetooth','Printer','PrintQueue','WSDPrintDevice','Dot4Print','Image') -or
        $_.Service -in @('BTHUSB','usbprint','WSDPrint'))
} | ForEach-Object { "$($_.PNPClass)|$($_.Service)|$($_.DeviceID)|$($_.ConfigManagerErrorCode)" } | Sort-Object)
$services = @(Get-CimInstance Win32_Service -Filter "Name='Spooler' OR Name='bthserv' OR Name='PrintNotify' OR Name='BTAGService'" |
    ForEach-Object { "$($_.Name)|$($_.StartMode)" } | Sort-Object)
$current = [ordered]@{
    Format = 1
    Computer = [Environment]::MachineName
    Started = $started
    Packages = $packages
    Peripherals = $peripherals
    Services = $services
    ExcludeDrivers = Read-MachineValue 'SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' 'ExcludeWUDriversInQualityUpdate'
    SearchOrder = Read-MachineValue 'SOFTWARE\Policies\Microsoft\Windows\DriverSearching' 'SearchOrderConfig'
}
if ($Mode -eq 'Before') {
    $data = [Text.Encoding]::UTF8.GetBytes(($current | ConvertTo-Json -Depth 4))
    $output = [IO.File]::Open($file, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $output.Write($data, 0, $data.Length) } finally { $output.Dispose() }
    Write-Output "Снимок сохранён. Пакетов драйверов — $($packages.Count). Устройств печати, сканирования и Bluetooth — $($peripherals.Count)."
    return
}

$expected = @($previous.Packages)
foreach ($name in $RemovedPackage) {
    if ($name -notmatch '^oem[0-9]+\.inf$') { throw "Неверное имя пакета $name." }
    $entry = @($expected | Where-Object { ($_ -split '\|')[0] -eq $name })
    if ($entry.Count -ne 1 -or ($entry[0] -split '\|')[1] -notin @('Display','Media','SoftwareComponent','Extension')) {
        throw "Пакет $name отсутствует в снимке или не относится к допустимым классам."
    }
    $expected = @($expected | Where-Object { $_ -ne $entry[0] })
}
$differences = @()
if (Compare-Object -ReferenceObject $expected -DifferenceObject $packages) { $differences += 'пакеты драйверов' }
foreach ($field in @('Peripherals','Services','ExcludeDrivers','SearchOrder')) {
    if ((ConvertTo-Json -InputObject $previous.$field -Compress) -cne (ConvertTo-Json -InputObject $current[$field] -Compress)) {
        $differences += $field
    }
}
if ($differences.Count -gt 0) { throw "Требуют проверки $(($differences -join ', '))." }
Write-Output "Сравнение $Mode завершено. Текущая загрузка обычная. Пакеты, состояния устройств, типы запуска служб и настройки автоустановки совпадают с ожидаемыми."

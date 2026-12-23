#Requires -Version 7.4
# Локальная сборка из дерева Git. Рабочие файлы, история и настройки ПК не копируются.
[CmdletBinding()]
param(
    [ValidatePattern('^(HEAD|[0-9a-f]{40})$')]
    [string] $Revision = 'HEAD',
    # Только контрольная сборка. Не записывает выпуск и не запускает тесты с записью в реестр.
    [switch] $CheckOnly,
    # Подготовка архивов без тестов, создающих временные ключи в реестре этого компьютера.
    [switch] $SkipRegistryTests
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw 'Для сборки нужен PowerShell x64 на Windows.'
}

function Export-KalibrSource([string] $Tree, [string] $Archive, [string] $Prefix) {
    # Ограничиваем пути до экспорта и проверяем фактический состав до распаковки.
    $files = @(
        '.gitattributes', '.gitignore', '.github/workflows/ci.yml', '.github/ISSUE_TEMPLATE/bug_report.yml',
        'global.json', 'Kalibr.sln', 'Directory.Build.props', 'README.md', 'RELEASE-NOTES.md', 'SECURITY.md',
        'docs/GUIDE.md', 'docs/images/kalibr-header.svg', 'docs/images/download.svg', 'docs/images/kalibr.png',
        'tools/make-icon.ps1', 'tools/prepare-release.ps1', 'tools/verify-driver-recovery.ps1'
    )
    $paths = $files + @('src', 'tests')
    git archive --format=zip "--prefix=$Prefix/" "--output=$Archive" $Tree -- @paths
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        $allowed = $files + @('src/Kalibr.App/Assets/Kalibr.ico', 'src/Kalibr.App/Assets/Kalibr-256.png',
            'src/Kalibr.App/app.manifest')
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName
            if (-not $name.StartsWith("$Prefix/") -or $name -match '(^|/)\.\.?(/|$)|[:\\]' -or
                (($entry.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000) {
                throw "Недопустимый путь в архиве — $name"
            }
            if (-not $entry.Name) { continue }
            $path = $name.Substring($Prefix.Length + 1)
            if ($path -cnotin $allowed -and $path -cnotmatch '^(src|tests)/(?!.*(?:/bin/|/obj/))[\w./-]+\.(cs|xaml|csproj)$') {
                throw "Проверьте дополнительный файл в исходниках — $path"
            }
            if ($path -notmatch '\.(png|ico)$') {
                $reader = [IO.StreamReader]::new($entry.Open())
                try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
                # В тестах используются вымышленные профили a и u.
                if ($text -match '(?i)[a-z]:[\\/]+Users[\\/]+(?![au][\\/]|Public[\\/]|Default[\\/])[\w.-]+[\\/]' -or
                    $text -match '(?i)\b[\w.+-]+@[\w.-]+\.[a-z]{2,}\b' -or
                    $text -match '(?i)\b(?:gh[pousr]_[\w]{28,}|github_pat_[\w]{30,}|S-1-5-21-(?:\d{7,}-){3}\d{3,})\b') {
                    throw "Возможные личные данные в файле $path. Проверьте содержимое перед выпуском."
                }
            }
        }
        foreach ($path in $allowed) {
            if (-not $zip.GetEntry("$Prefix/$path")) { throw "Отсутствует файл $path" }
        }
    }
    finally { $zip.Dispose() }
}

function Get-KalibrPackageFolder([string] $Id, [string[]] $Caches) {
    if ($Id -notmatch '^[\w.-]+/[\w.+-]+$') { throw "Некорректное имя пакета — $Id" }
    foreach ($cache in $Caches) {
        $folder = Join-Path $cache $Id.ToLowerInvariant()
        if (Test-Path -LiteralPath $folder -PathType Container) { return $folder }
    }
    throw "Не найден пакет $Id"
}

function Copy-KalibrNotices([string] $Destination) {
    $obj = 'src/Kalibr.App/obj'
    $assets = Get-Content "$obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    $framework = ([xml](Get-Content 'Directory.Build.props' -Raw)).Project.PropertyGroup.TargetFramework
    $deps = Get-Content "$obj/Release/$framework/win-x64/Kalibr.deps.json" -Raw | ConvertFrom-Json -AsHashtable
    $runtimeVersions = foreach ($pack in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App') {
        $matchesForPack = @($deps.libraries.Keys -like "runtimepack.$pack.Runtime.win-x64/*")
        if ($matchesForPack.Count -ne 1) { throw "Не удалось определить версию $pack." }
        [version]($matchesForPack[0].Split('/')[-1])
    }
    if ($runtimeVersions[0] -ne $runtimeVersions[1] -or $runtimeVersions[0].Major -ne 10 -or
        $runtimeVersions[0] -lt [version]'10.0.16') {
        throw "Проверьте версии встроенных компонентов .NET и WPF — $runtimeVersions"
    }
    Write-Host "Встроенные компоненты .NET и WPF — $($runtimeVersions[0])"
    $core = Get-KalibrPackageFolder "Microsoft.NETCore.App.Runtime.win-x64/$($runtimeVersions[0])" $assets.packageFolders.Keys
    $coreMeta = ([xml](Get-Content "$core/*.nuspec" -Raw)).package.metadata
    foreach ($item in $deps.libraries.GetEnumerator()) {
        # ILLink применяется при сборке и не входит в исполняемый файл.
        if ($item.Value.type -eq 'project' -or $item.Key -like 'Microsoft.NET.ILLink.Tasks/*') { continue }
        $id = $item.Key -replace '^runtimepack\.', ''
        $folder = Get-KalibrPackageFolder $id $assets.packageFolders.Keys
        $notices = @(Get-ChildItem -LiteralPath $folder -File |
            Where-Object Name -Match '^(license(\.(txt|md))?|third-?party-?notices\.txt)$')
        $target = Join-Path $Destination ($id.Replace('/', '-'))
        [IO.Directory]::CreateDirectory($target) | Out-Null
        $notices | Copy-Item -Destination $target
        if (-not ($notices.Name -match '^license')) {
            # Часть пакетов .NET 10 хранит только идентификатор MIT в .nuspec.
            # Используем текст из того же коммита .NET и сохраняем авторство пакета.
            $meta = ([xml](Get-Content "$folder/*.nuspec" -Raw)).package.metadata
            if ($meta.license.type -ne 'expression' -or $meta.license.InnerText -ne 'MIT' -or
                $coreMeta.license.InnerText -ne 'MIT' -or -not $meta.copyright -or
                $meta.repository.url -ne 'https://github.com/dotnet/dotnet' -or
                $meta.repository.url -ne $coreMeta.repository.url -or -not $meta.repository.commit -or
                $meta.repository.commit -ne $coreMeta.repository.commit) {
                throw "Не найдена лицензия $id"
            }
            $text = Get-Content -LiteralPath "$core/LICENSE.TXT" -Raw
            Set-Content -LiteralPath "$target/LICENSE.TXT" -Encoding utf8NoBOM -Value @($id, $meta.copyright, '', $text)
        }
    }
}

function Build-KalibrPackage([string] $Work, [string] $Version, [string] $Dotnet, [switch] $CheckOnly) {
    $binary = Join-Path $Work 'Kalibr'
    $results = Join-Path $Work 'results'
    & $Dotnet build Kalibr.sln -c Release -p:NuGetAuditMode=all --disable-build-servers -m:1
    $filter = 'FullyQualifiedName~Kalibr.Core.Tests.|Category=Portable'
    if ($CheckOnly -or $SkipRegistryTests) {
        # У старых ревизий даже читающие тесты RegistryIntegrationTests удаляют тестовый ключ в Dispose.
        $filter = "($filter)&FullyQualifiedName!~RegistryIntegrationTests&FullyQualifiedName!~CatalogRegistryWritesRoundTripInIsolatedWindowsKeys"
    }
    & $Dotnet test Kalibr.sln -c Release --no-build --filter $filter --logger trx --results-directory $results -m:1
    $reports = @(Get-ChildItem -LiteralPath $results -Filter '*.trx')
    if ($reports.Count -ne 2) { throw 'Нужны результаты обоих тестовых проектов.' }
    foreach ($report in $reports) {
        $counts = ([xml](Get-Content $report.FullName -Raw)).TestRun.ResultSummary.Counters
        if ([int]$counts.total -lt 1 -or $counts.passed -ne $counts.total) {
            throw 'В выбранном наборе есть пропущенные или непройденные тесты.'
        }
    }
    # Имена типов, созданных RegexGenerator, зависят от полного пути к исходникам.
    # Отображаем случайную временную папку в один и тот же путь только при публикации.
    $options = @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=None', '-p:DebugSymbols=false', '-p:NuGetAuditMode=all',
        "-p:PathMap=$((Get-Location).Path)=/_")
    & $Dotnet publish src/Kalibr.App/Kalibr.App.csproj -c Release -r win-x64 --self-contained true @options -o $binary
    $exe = Get-Item -LiteralPath (Join-Path $binary 'Kalibr.exe')
    if ($exe.VersionInfo.ProductVersion -ne $Version -or @(Get-ChildItem $binary -Force).Count -ne 1) {
        throw 'Ожидался один Kalibr.exe с версией из Directory.Build.props.'
    }
    Copy-Item -LiteralPath 'RELEASE-NOTES.md' -Destination $binary
    Copy-KalibrNotices (Join-Path $binary 'notices')
    Write-Host "SHA-256 Kalibr.exe — $((Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash)"
    [IO.Compression.ZipFile]::CreateFromDirectory($binary, "$binary.zip", [IO.Compression.CompressionLevel]::Optimal, $true)
}

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
# Временная копия исходников не содержит локальный SDK из рабочей папки.
$dotnetHost = Join-Path $root '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnetHost -PathType Leaf)) { $dotnetHost = 'dotnet' }
Push-Location -LiteralPath $root
try {
    $tree = git rev-parse --verify "$Revision^{tree}"
    $props = git show "$($tree):Directory.Build.props"
    $version = ([xml]($props -join [Environment]::NewLine)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Проверьте версию в Directory.Build.props.' }
    $output = Join-Path $root "publish/Kalibr/$version"
    if (-not $CheckOnly -and (Test-Path -LiteralPath $output)) { throw "Папка выпуска уже существует — $output" }

    $work = [IO.Directory]::CreateTempSubdirectory('Kalibr-release-').FullName
    try {
        $prefix = "Kalibr-$version"
        $source = Join-Path $work "$prefix-source.zip"
        Export-KalibrSource $tree $source $prefix
        [IO.Compression.ZipFile]::ExtractToDirectory($source, $work)
        Push-Location -LiteralPath (Join-Path $work $prefix)
        try {
            foreach ($doc in 'README.md', 'RELEASE-NOTES.md', 'docs/GUIDE.md') {
                if (-not (Get-Content $doc -Raw).Contains("/releases/download/v$version/Kalibr.zip")) {
                    throw "Проверьте ссылку на архив программы в $doc"
                }
            }
            Build-KalibrPackage $work $version $dotnetHost -CheckOnly:$CheckOnly
        }
        finally { Pop-Location }

        if ($CheckOnly) {
            Write-Host "Контрольная сборка $version завершена. Папка выпуска не изменялась."
            return
        }

        $archives = @($source, (Join-Path $work 'Kalibr.zip'))
        $checksums = foreach ($archive in $archives) {
            $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
            "$hash  $([IO.Path]::GetFileName($archive))"
        }
        New-Item -ItemType Directory -Path $output | Out-Null
        Copy-Item -LiteralPath $archives -Destination $output
        Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Value $checksums -Encoding utf8NoBOM
        Write-Host "Подготовлен выпуск $version в $output"
        $checksums
    }
    finally {
        $actual = (Resolve-Path -LiteralPath $work).Path
        $temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\')
        if ($actual -ne $work -or (Split-Path -Parent $actual) -ne $temp -or
            (Split-Path -Leaf $actual) -notlike 'Kalibr-release-?*' -or (Get-Item -LiteralPath $actual).LinkType) {
            throw 'Временная папка изменилась. Автоматическая очистка отменена.'
        }
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
finally { Pop-Location }

# Збирає whisper-cli.exe з бекендом Vulkan і кладе його в publish\whisper\vulkan.
#
# Навіщо: та сама повна модель large-v3-q5_0 з тим самим VAD на інтегрованій
# відеокарті Intel Arc (Core Ultra 5 125H) розпізнає вп'ятеро швидше, ніж офіційна
# процесорна збірка. Готової Vulkan-збірки під Windows whisper.cpp не публікує
# (є лише CPU, BLAS і CUDA), тож вона збирається тут.
#
# Збірка статична: на машині людини їй потрібен лише vulkan-1.dll, який ставить
# драйвер відеокарти. Немає драйвера чи відеокарти — застосунок бере процесорну
# збірку з publish\whisper, тож ця тека лише прискорює, а не є умовою.
#
# Інструменти — MSYS2 UCRT64 (gcc, cmake, ninja, Vulkan-заголовки, glslc), без
# Visual Studio і без прав адміністратора. MSYS2 розпаковується в кеш один раз.

param(
    # Тег whisper.cpp. Закріплений, а не latest: збірка має відтворюватися.
    [string]$Tag = "v1.9.6",
    [string]$Destination = "$PSScriptRoot\..\publish\whisper\vulkan",
    [string]$Cache = (Join-Path ([System.IO.Path]::GetTempPath()) "stlth-whisper-build")
)

$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force -Path $Cache | Out-Null
$msys = Join-Path $Cache "msys64"
$bash = Join-Path $msys "usr\bin\bash.exe"

if (-not (Test-Path $bash)) {
    Write-Host "== ставлю MSYS2 у $Cache ==" -ForegroundColor Cyan
    # Найсвіжіший датований реліз інсталятора; nightly пропускається.
    $releases = Invoke-RestMethod -Uri "https://api.github.com/repos/msys2/msys2-installer/releases?per_page=10" `
        -Headers @{ "User-Agent" = "stlth-recorder" }
    $asset = $releases |
        Where-Object { $_.tag_name -notlike "nightly*" } |
        ForEach-Object { $_.assets } |
        Where-Object { $_.name -match '^msys2-base-x86_64-\d+\.tar\.xz$' } |
        Select-Object -First 1
    if (-not $asset) { throw "Не знайшов архів msys2-base-x86_64 у релізах MSYS2" }

    $archive = Join-Path $Cache $asset.name
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $archive -UseBasicParsing
    # tar із Windows 10+ розпаковує .tar.xz.
    tar -xJf $archive -C $Cache
    if ($LASTEXITCODE -ne 0) { throw "Не вдалося розпакувати $archive" }
    Remove-Item $archive -Force
}

function Invoke-Msys([string]$command) {
    $env:MSYSTEM = 'UCRT64'
    $env:CHERE_INVOKING = '1'
    & $bash -lc $command
    if ($LASTEXITCODE -ne 0) { throw "MSYS2: команда завершилась з кодом $LASTEXITCODE`n$command" }
}

Write-Host "== інструменти збірки ==" -ForegroundColor Cyan
Invoke-Msys "pacman -Sy --noconfirm --needed mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-cmake mingw-w64-ucrt-x86_64-ninja mingw-w64-ucrt-x86_64-vulkan-devel mingw-w64-ucrt-x86_64-shaderc git"

$source = Join-Path $Cache "whisper.cpp-$Tag"
if (-not (Test-Path $source)) {
    Write-Host "== whisper.cpp $Tag ==" -ForegroundColor Cyan
    git clone --quiet --depth 1 --branch $Tag https://github.com/ggml-org/whisper.cpp.git $source
    if ($LASTEXITCODE -ne 0) { throw "Не вдалося отримати whisper.cpp $Tag" }
}

Write-Host "== збірка з Vulkan ==" -ForegroundColor Cyan
$unixSource = (& (Join-Path $msys "usr\bin\cygpath.exe") -u $source)
# GGML_NATIVE=OFF і явний AVX2: збірка не має залежати від процесора машини, на якій
# її зібрали. Статичне компонування — щоб поруч не треба було класти libstdc++ та інші
# бібліотеки MinGW.
Invoke-Msys ("cd '$unixSource' && cmake -S . -B build-vulkan -G Ninja -DCMAKE_BUILD_TYPE=Release " +
    "-DGGML_VULKAN=ON -DGGML_NATIVE=OFF -DGGML_AVX=ON -DGGML_AVX2=ON -DGGML_FMA=ON -DGGML_F16C=ON -DGGML_BMI2=ON " +
    "-DGGML_BACKEND_DL=OFF -DBUILD_SHARED_LIBS=OFF -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_SERVER=OFF " +
    "-DCMAKE_EXE_LINKER_FLAGS='-static -static-libgcc -static-libstdc++' && " +
    "cmake --build build-vulkan --target whisper-cli -j")

$cli = Join-Path $source "build-vulkan\bin\whisper-cli.exe"
if (-not (Test-Path $cli)) { throw "Збірка не дала whisper-cli.exe" }

# Перевірити, що збірка справді самодостатня: з бібліотек MinGW не має бути нічого.
$objdump = Join-Path $msys "ucrt64\bin\objdump.exe"
$foreign = & $objdump -p $cli | Select-String "DLL Name: (lib\S+|.*gcc.*|.*stdc\+\+.*|.*winpthread.*)"
if ($foreign) { throw "whisper-cli.exe тягне бібліотеки MinGW: $($foreign -join ', ')" }

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
Copy-Item $cli -Destination $Destination -Force

Write-Host "== покладено ==" -ForegroundColor Cyan
Get-ChildItem $Destination | ForEach-Object {
    Write-Host ("  {0}  {1:N1} МБ" -f $_.Name, ($_.Length / 1MB))
}

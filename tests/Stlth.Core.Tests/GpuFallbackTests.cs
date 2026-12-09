using System.Text;
using Stlth.Core.Storage;
using Stlth.Core.Transcription;

namespace Stlth.Core.Tests;

/// <summary>
/// Велика модель на інтегрованій відеокарті через Vulkan розпізнає зустріч приблизно
/// вп'ятеро швидше, ніж на процесорі. Але відеокарти, драйвера Vulkan чи справного
/// запуску може не бути — і тоді транскрипт мусить вийти так само, як раніше, з
/// процесорної збірки, а не не вийти зовсім.
/// </summary>
public sealed class GpuFallbackTests : IClassFixture<GpuFallbackTests.InstalledModels>, IDisposable
{
    private const string GpuWords = "words from the gpu";
    private const string CpuWords = "words from the cpu";

    private readonly InstalledModels _models;
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly string _session;

    public GpuFallbackTests(InstalledModels models)
    {
        _models = models;
        _session = Path.Combine(_dir, "session");
        Directory.CreateDirectory(_session);
        WriteSilentWav(Path.Combine(_session, Track.Mic.File));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task The_gpu_build_is_used_when_it_works()
    {
        var gpu = FakeWhisper("gpu", GpuWords);
        var cpu = FakeWhisper("cpu", CpuWords);

        var transcript = await Transcribe(cpu, gpu);

        Assert.Contains(GpuWords, transcript);
        Assert.DoesNotContain(CpuWords, transcript);
        Assert.False(Ran("cpu"), "процесорну збірку запустили, хоча відеокарта впоралась");
    }

    [Fact]
    public async Task A_gpu_build_that_fails_falls_back_to_the_cpu()
    {
        var gpu = FailingWhisper("gpu");
        var cpu = FakeWhisper("cpu", CpuWords);

        var transcript = await Transcribe(cpu, gpu);

        Assert.True(Ran("gpu"), "відеокарту навіть не спробували");
        Assert.Contains(CpuWords, transcript);
    }

    [Fact]
    public async Task A_gpu_build_that_cannot_even_start_falls_back_to_the_cpu()
    {
        // Так виглядає збірка, якій бракує бібліотеки чи яку відкинула система:
        // процес не стартує взагалі.
        var gpu = Path.Combine(_dir, "broken", "whisper-cli.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(gpu)!);
        File.WriteAllBytes(gpu, Encoding.ASCII.GetBytes("not a program"));
        var cpu = FakeWhisper("cpu", CpuWords);

        var transcript = await Transcribe(cpu, gpu);

        Assert.Contains(CpuWords, transcript);
    }

    [Fact]
    public async Task Without_a_gpu_build_the_cpu_build_is_used_as_before()
    {
        var gpu = Path.Combine(_dir, "nowhere", "whisper-cli.exe");
        var cpu = FakeWhisper("cpu", CpuWords);

        var transcript = await Transcribe(cpu, gpu);

        Assert.Contains(CpuWords, transcript);
    }

    [Fact]
    public async Task The_gpu_build_alone_is_enough_to_transcribe()
    {
        var gpu = FakeWhisper("gpu", GpuWords);
        var cpu = Path.Combine(_dir, "nowhere", "whisper-cli.exe");

        var transcriber = new Transcriber(cpu, _models.Installer, gpu);

        Assert.True(transcriber.IsAvailable);
        Assert.Null(transcriber.UnavailableReason);
        Assert.Contains(GpuWords, await Transcribe(cpu, gpu));
    }

    [Fact]
    public async Task When_both_builds_fail_the_failure_is_reported_not_hidden()
    {
        var gpu = FailingWhisper("gpu");
        var cpu = FailingWhisper("cpu");

        await Assert.ThrowsAsync<TranscriptionException>(() => Transcribe(cpu, gpu));
        Assert.True(Ran("cpu"), "після відмови відеокарти процесор навіть не спробували");
    }

    [Fact]
    public void The_gpu_build_lives_in_its_own_folder_next_to_the_cpu_build()
    {
        Assert.Equal(
            Path.Combine(AppContext.BaseDirectory, "whisper", "vulkan", "whisper-cli.exe"),
            Transcriber.DefaultGpuExecutable);
        Assert.Equal(
            Path.Combine(AppContext.BaseDirectory, "whisper", "whisper-cli.exe"),
            Transcriber.DefaultExecutable);
    }

    private async Task<string> Transcribe(string cpu, string gpu)
    {
        var transcriber = new Transcriber(cpu, _models.Installer, gpu);
        var path = await transcriber.TranscribeAsync(_session);
        return await File.ReadAllTextAsync(path);
    }

    /// <summary>Підробний whisper-cli: друкує один сегмент і відзначає, що його запускали.</summary>
    private string FakeWhisper(string name, string words)
    {
        var script = Path.Combine(_dir, name, "whisper-cli.cmd");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.WriteAllText(script,
            "@echo off\r\n" +
            "chcp 65001 >nul\r\n" +
            $"echo ran>> \"{Marker(name)}\"\r\n" +
            $"echo [00:00:01.000 --^> 00:00:02.000]   {words}\r\n" +
            "exit /b 0\r\n",
            new UTF8Encoding(false));
        return script;
    }

    /// <summary>Підробний whisper-cli, що відмовляє, як відмовляє збірка без робочої відеокарти.</summary>
    private string FailingWhisper(string name)
    {
        var script = Path.Combine(_dir, name, "whisper-cli.cmd");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.WriteAllText(script,
            "@echo off\r\n" +
            $"echo ran>> \"{Marker(name)}\"\r\n" +
            "echo ggml_vulkan: no devices found 1>&2\r\n" +
            "exit /b 1\r\n",
            new UTF8Encoding(false));
        return script;
    }

    private string Marker(string name) => Path.Combine(_dir, name + ".ran");

    private bool Ran(string name) => File.Exists(Marker(name));

    private static void WriteSilentWav(string path)
    {
        const int sampleRate = 48000;
        var data = new byte[sampleRate * 2];
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write((uint)(36 + data.Length));
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16u);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((uint)sampleRate);
        writer.Write((uint)(sampleRate * 2));
        writer.Write((ushort)2);
        writer.Write((ushort)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write((uint)data.Length);
        writer.Write(data);
    }

    /// <summary>
    /// Моделі потрібного розміру без вмісту: підробному whisper їх не читати, а
    /// <see cref="ModelInstaller"/> вважає встановленим лише файл, близький до
    /// справжнього розміру. Розмір задається без запису байтів.
    /// </summary>
    public sealed class InstalledModels : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

        public InstalledModels()
        {
            foreach (var model in ModelInstaller.Required)
            {
                using var file = File.Create(Path.Combine(_dir, model.Name));
                file.SetLength(model.ApproxBytes);
            }

            Installer = new ModelInstaller(_dir);
        }

        public ModelInstaller Installer { get; }

        public void Dispose() => Directory.Delete(_dir, recursive: true);
    }
}

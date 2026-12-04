using System;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KeyFlow;

internal sealed class UpdateSession(UpdatePlatform platform) : IDisposable
{
    private readonly GitHubUpdates updates = new();
    private readonly CancellationTokenSource stop = new();
    private bool disposed;
    private Version? announced;

    public SlogRelease? Release { get; private set; }
    public bool Busy { get; private set; }
    public string Message { get; private set; } = "Проверка использует публичные релизы Слога на GitHub.";
    public event Action? Changed;
    public event Action<Version>? FoundAutomatically;

    public async Task CheckAsync(bool automatic)
    {
        if (disposed || Busy) return;
        Busy = true;
        SetMessage("Проверяю обновления на GitHub…");
        try
        {
            Release = await updates.CheckAsync(GitHubUpdates.CurrentVersion, platform, stop.Token);
            SetMessage(Release is null ? "Установлена актуальная версия." : Release.Package is null
                ? $"Доступна версия {Release.Version}. Пакет для этой системы можно проверить на странице релиза."
                : $"Доступна версия {Release.Version}.");
            if (!disposed && automatic && Release?.Package is not null && announced != Release.Version)
            {
                announced = Release.Version;
                FoundAutomatically?.Invoke(Release.Version);
            }
        }
        catch (OperationCanceledException) { SetMessage("Проверку обновлений прервал тайм-аут. Попробуйте ещё раз."); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or JsonException)
        {
            SetMessage("Не удалось проверить релиз GitHub. Проверьте соединение и повторите попытку.");
        }
        finally { Finish(); }
    }

    public async Task DownloadAsync(Action<string, Version> ready, string successMessage)
    {
        if (disposed || Busy || Release is not { Package: { } package } release) return;
        Busy = true;
        SetMessage($"Скачиваю Слог {release.Version}…");
        try
        {
            var progress = new Progress<int>(percent =>
            {
                if (Busy) SetMessage($"Скачиваю Слог {release.Version} · {percent}%");
            });
            string path = await updates.DownloadAsync(package, progress, stop.Token);
            if (disposed) return;
            SetMessage(successMessage);
            ready(path, release.Version);
        }
        catch (OperationCanceledException) { SetMessage("Загрузка прервалась. Попробуйте ещё раз."); }
        catch (InvalidDataException error) { SetMessage(error.Message); }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            SetMessage("Не удалось загрузить или открыть обновление. Повторите попытку или откройте релиз на GitHub.");
        }
        finally { Finish(); }
    }

    private void SetMessage(string message)
    {
        if (disposed) return;
        Message = message;
        Changed?.Invoke();
    }

    private void Finish()
    {
        Busy = false;
        if (!disposed) Changed?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stop.Cancel();
        stop.Dispose();
    }
}

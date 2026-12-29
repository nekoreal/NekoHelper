using System.IO;
using System.Net.Sockets;
using TL;

namespace NekoHelper.App;

internal sealed class TelegramDelivery(CancellationToken cancellation)
{
    public const string Unconfirmed = "Telegram не подтвердил доставку. Проверь чат перед повторной отправкой.";
    private enum Stage { Preparing, Encoding, Uploading, Sending }
    private Stage stage;
    private int delivered;

    public void BeginEncoding() => stage = Stage.Encoding;

    public async Task<string?> SendAttachmentAsync(Func<Task<InputFileBase>> upload,
        Func<Task<string?>> reconnect, Func<InputFileBase, Task<Message>> send)
    {
        stage = Stage.Uploading;
        cancellation.ThrowIfCancellationRequested();
        InputFileBase file;
        try
        {
            file = await upload();
        }
        catch (Exception error) when (!cancellation.IsCancellationRequested && IsConnectionFailure(error))
        {
            // Upload only stages bytes. Never repeat the call that creates a message.
            if (await reconnect() is { } problem)
                return WithCount(problem);
            cancellation.ThrowIfCancellationRequested();
            file = await upload();
        }
        return await SendAsync(() => send(file));
    }

    public async Task<string?> SendAsync(Func<Task<Message>> send)
    {
        cancellation.ThrowIfCancellationRequested();
        stage = Stage.Sending;
        if (await send() is not { id: > 0 })
            return WithCount(Unconfirmed);
        delivered++;
        return null;
    }

    public static bool IsConnectionFailure(Exception error) => error switch
    {
        RpcException => false,
        SocketException or TimeoutException or OperationCanceledException or ObjectDisposedException
            or WTelegram.WTException or IOException { InnerException: SocketException } => true,
        _ => false
    };

    public string WithCount(string message) => delivered == 0 ? message : $"Уже отправлено файлов: {delivered}. {message}";

    public string DescribeFailure(Exception error)
    {
        if (cancellation.IsCancellationRequested && stage != Stage.Sending)
            return WithCount("Отправка отменена.");
        string problem = stage switch
        {
            Stage.Encoding => "Не удалось подготовить фото. Скопируй его ещё раз.",
            Stage.Uploading when error is UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException =>
                "Не удалось прочитать файл. Проверь, что он доступен.",
            Stage.Uploading => "Вложение не загрузилось в Telegram. Проверь соединение и повтори команду.",
            Stage.Sending => Unconfirmed,
            _ => "Не удалось подготовить отправку. Проверь подключение Telegram."
        };
        // Avoid exposing paths, clipboard contents or credentials in the overlay.
        var cause = error.GetBaseException();
        string code = cause is SocketException socket ? socket.SocketErrorCode.ToString() : cause.GetType().Name;
        return WithCount($"{problem} ({code})");
    }
}

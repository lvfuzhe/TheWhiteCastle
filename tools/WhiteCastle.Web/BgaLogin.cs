using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace WhiteCastle.Web;

sealed record BgaLoginInfo(string Username, bool HasSession, bool HasSavedPassword, bool RememberPassword,
    bool StorageError);
sealed record BgaRememberPassword(bool RememberPassword);

sealed class BgaLogin(string path, IDataProtector protection, Func<BgaClient> newClient) : IDisposable
{
    sealed record SavedLogin(string Username = null, string Password = null, bool RememberPassword = true);

    readonly SemaphoreSlim gate = new(1);
    BgaClient session;
    string sessionUser;
    bool storageError;

    public async Task<BgaLoginInfo> Update(bool? remember, bool forget, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var previous = Load();
            if (forget)
            {
                var cleared = new SavedLogin(RememberPassword: previous.RememberPassword);
                Save(cleared);
                session?.Dispose();
                session = null;
                sessionUser = null;
                return Info(cleared);
            }
            if (remember is not bool enabled) return Info(previous);
            var next = previous with { RememberPassword = enabled, Password = enabled ? previous.Password : null };
            Save(next);
            return Info(next);
        }
        finally { gate.Release(); }
    }

    public async Task<Rules> Read(BgaImportRequest request, string table, int seed, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        try
        {
            await gate.WaitAsync(ct);
            try
            {
                var previous = Load();
                var username = request.Username?.Trim();
                if (string.IsNullOrEmpty(username)) username = sessionUser ?? previous.Username;
                string entered = request.Password;
                if (string.IsNullOrEmpty(username) || username.Length > 254 || entered?.Length > 1024)
                    throw new ArgumentException("请输入有效的 BGA 账号和密码。");
                string remembered = username == previous.Username ? previous.Password : null;
                bool remember = request.RememberPassword ?? previous.RememberPassword;
                string password = string.IsNullOrEmpty(entered) ? (remember ? remembered : null) : entered;
                if (!remember && (previous.RememberPassword || previous.Password != null))
                    Save(previous = previous with { RememberPassword = false, Password = null });

                if (string.IsNullOrEmpty(entered) && session != null && sessionUser == username)
                {
                    try { return await session.Read(table, seed, ct); }
                    catch (BgaAccessException) when (password != null) { }
                    catch (BgaAccessException)
                    {
                        throw new InvalidOperationException("BGA 会话可能已过期或无权查看该对局。请确认对局权限，或输入密码重新登录。");
                    }
                }
                if (string.IsNullOrEmpty(password)) throw new ArgumentException("请输入 BGA 密码以登录。");

                var client = newClient();
                try { await client.Login(username, password, ct); }
                catch
                {
                    client.Dispose();
                    throw;
                }
                session?.Dispose();
                session = client;
                sessionUser = username;
                var next = new SavedLogin(username, remember ? password : null, remember);
                if (next != previous || storageError) Save(next, allowFailure: remember);
                return await session.Read(table, seed, ct);
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new InvalidOperationException("连接 BGA 超时，请重试。");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("无法读取 BGA 盘面，请检查网络和该对局的访问权限。");
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or
            OverflowException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            throw new InvalidOperationException("BGA 返回的盘面数据不完整或格式已变化。");
        }
    }

    BgaLoginInfo Info(SavedLogin current)
    {
        string username = sessionUser ?? current.Username;
        return new(username, session != null, current.Username == username && current.Password != null,
            current.RememberPassword, storageError);
    }

    SavedLogin Load()
    {
        try
        {
            var login = JsonSerializer.Deserialize<SavedLogin>(protection.Unprotect(File.ReadAllText(path)))
                ?? new SavedLogin();
            return login;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new SavedLogin();
        }
        catch (Exception error) when (IsStorageError(error))
        {
            storageError = true;
            return new SavedLogin();
        }
    }

    void Save(SavedLogin next, bool allowFailure = false)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            File.WriteAllText(temporary, protection.Protect(JsonSerializer.Serialize(next)));
            File.Move(temporary, path, overwrite: true);
            storageError = false;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            storageError = true;
            try { File.Delete(temporary); }
            catch (Exception cleanupError) when (IsStorageError(cleanupError)) { }
            if (!allowFailure)
                throw new InvalidOperationException("无法更新本机的 BGA 登录设置，请检查文件权限。");
        }
    }

    static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or CryptographicException or JsonException;

    public void Dispose()
    {
        session?.Dispose();
        gate.Dispose();
    }
}

using SQLite;
using MilaCollect.Models;

namespace MilaCollect.Services;

public class DatabaseService
{
    private static DatabaseService? _instance;
    public static DatabaseService Instance => _instance ??= new DatabaseService();

    private SQLiteAsyncConnection? _connection;
    private readonly SemaphoreSlim _initLock = new(1, 1);

    private DatabaseService() { }

    private async Task<SQLiteAsyncConnection> GetConnectionAsync()
    {
        if (_connection != null) return _connection;

        await _initLock.WaitAsync();
        try
        {
            if (_connection != null) return _connection;

            var dbPath = Path.Combine(FileSystem.AppDataDirectory, "milacollect.db3");
            var connection = new SQLiteAsyncConnection(dbPath);
            await connection.CreateTableAsync<SavedResponse>();
            await connection.CreateTableAsync<LocalForm>();
            await EnsureResponseUidsAsync(connection);
            _connection = connection;
            return _connection;
        }
        finally
        {
            _initLock.Release();
        }
    }

    /// <summary>Respostas antigas (antes do ResponseUid): ganham um UUID e o aparelho atual, uma vez.</summary>
    private static async Task EnsureResponseUidsAsync(SQLiteAsyncConnection db)
    {
        var missing = await db.QueryAsync<SavedResponse>("SELECT * FROM SavedResponse WHERE ResponseUid IS NULL OR ResponseUid = ''");
        if (missing.Count == 0) return;
        var deviceId = DeviceIdentity.Id;
        var deviceName = DeviceIdentity.Name;
        await db.RunInTransactionAsync(conn =>
        {
            foreach (var r in missing)
                conn.Execute("UPDATE SavedResponse SET ResponseUid = ?, DeviceId = COALESCE(DeviceId, ?), DeviceName = COALESCE(DeviceName, ?) WHERE Id = ?",
                    Guid.NewGuid().ToString(), deviceId, deviceName, r.Id);
        });
    }

    // ===================== Respostas =====================

    public async Task<int> SaveResponseAsync(SavedResponse response)
    {
        var db = await GetConnectionAsync();
        if (string.IsNullOrEmpty(response.ResponseUid))
        {
            response.ResponseUid = Guid.NewGuid().ToString();
            response.DeviceId ??= DeviceIdentity.Id;
            response.DeviceName ??= DeviceIdentity.Name;
        }
        if (response.Id == 0)
            await db.InsertAsync(response);
        else
            await db.UpdateAsync(response);
        return response.Id;
    }

    public async Task<List<SavedResponse>> GetAllResponsesAsync()
    {
        var db = await GetConnectionAsync();
        return await db.Table<SavedResponse>()
                        .OrderByDescending(r => r.CreatedAt)
                        .ToListAsync();
    }

    public async Task<List<SavedResponse>> GetResponsesForFormAsync(string formId)
    {
        var db = await GetConnectionAsync();
        return await db.Table<SavedResponse>()
                        .Where(r => r.FormId == formId)
                        .OrderBy(r => r.CreatedAt)
                        .ToListAsync();
    }

    public async Task<int> CountResponsesAsync(string formId)
    {
        var db = await GetConnectionAsync();
        return await db.Table<SavedResponse>().Where(r => r.FormId == formId).CountAsync();
    }

    public async Task<SavedResponse?> GetResponseAsync(int id)
    {
        var db = await GetConnectionAsync();
        return await db.Table<SavedResponse>()
                        .Where(r => r.Id == id)
                        .FirstOrDefaultAsync();
    }

    public async Task<SavedResponse?> GetResponseByUidAsync(string uid)
    {
        var db = await GetConnectionAsync();
        return await db.Table<SavedResponse>().Where(r => r.ResponseUid == uid).FirstOrDefaultAsync();
    }

    public async Task DeleteResponseAsync(int id)
    {
        var db = await GetConnectionAsync();
        await db.DeleteAsync<SavedResponse>(id);
        MediaService.DeleteForResponse(id); // fotos e áudios da resposta
    }

    public async Task DeleteResponsesForFormAsync(string formId)
    {
        var db = await GetConnectionAsync();
        var ids = await db.QueryScalarsAsync<int>("SELECT Id FROM SavedResponse WHERE FormId = ?", formId);
        await db.ExecuteAsync("DELETE FROM SavedResponse WHERE FormId = ?", formId);
        foreach (var id in ids) MediaService.DeleteForResponse(id);
    }

    /// <summary>
    /// Marca como sincronizada. Se <paramref name="expectedUpdatedAt"/> não bate (a resposta foi editada durante o
    /// envio), não marca: a versão nova vai na próxima sincronização.
    /// </summary>
    public async Task<bool> MarkSyncedAsync(int id, DateTime? expectedUpdatedAt = null)
    {
        var db = await GetConnectionAsync();
        var response = await GetResponseAsync(id);
        if (response is null || response.IsDraft) return false;
        if (expectedUpdatedAt is not null && response.UpdatedAt != expectedUpdatedAt) return false;

        response.SyncedAt = DateTime.UtcNow;
        await db.UpdateAsync(response);
        return true;
    }

    // ===================== Pesquisas =====================

    public async Task<List<LocalForm>> GetAllFormsAsync()
    {
        var db = await GetConnectionAsync();
        return await db.Table<LocalForm>().ToListAsync();
    }

    public async Task SaveFormAsync(LocalForm form)
    {
        var db = await GetConnectionAsync();
        await db.InsertOrReplaceAsync(form);
    }

    public async Task DeleteFormAsync(string id)
    {
        var db = await GetConnectionAsync();
        await db.DeleteAsync<LocalForm>(id);
    }
}

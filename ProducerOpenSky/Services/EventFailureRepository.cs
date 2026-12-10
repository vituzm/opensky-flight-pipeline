using ProducerOpenSky.Interfaces;
using ProducerOpenSky.Models.Config;
using Microsoft.Extensions.Options;
using System.Text;
using RocksDbSharp;

namespace ProducerOpenSky.Services;

class EventFailureRepository : IEventFailureRepository, IDisposable
{
    private readonly DbOptions _options;
    private readonly string _path;
    private RocksDb _db;

    public EventFailureRepository(IOptions<EventFailureRepositoryOptions> eventFailureRepositoryOptions)
    {

        _options = new DbOptions()
            .SetCreateIfMissing(true)
            .IncreaseParallelism(Environment.ProcessorCount);

        _path = Path.Combine(AppContext.BaseDirectory, eventFailureRepositoryOptions.Value.BasePath);

        _db = RocksDb.Open(_options, _path);
    }

    public void SaveMessageFailure(string key, byte[] values)
    {
        _db.Put(Encoding.UTF8.GetBytes(key), values);
    }


    public Dictionary<string, byte[]> GetAllMessageFailures()
    {
        var failedMessages = new Dictionary<string, byte[]>();

        using var iterator = _db.NewIterator();

        for (iterator.SeekToFirst(); iterator.Valid(); iterator.Next())
        {
            failedMessages.Add(iterator.StringKey(), iterator.Value()); // Faz a conversão automáticamente em key
        }

        return failedMessages;
    }

    public bool HasData()
    {
        using var iterator = _db.NewIterator();
        
        iterator.SeekToFirst();
        
        // Returns true if there is at least one valid key-value pair
        return iterator.Valid();
    }

    public void RemoveMessage(string key)
    {
        _db.Remove(key);
    }

    public void Dispose()
    {
        _db?.Dispose();
    }
}
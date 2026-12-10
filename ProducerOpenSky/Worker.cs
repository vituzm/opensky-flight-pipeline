
using System.Text.Json;
using ProducerOpenSky.Interfaces;
using ProducerOpenSky.Models;
using Microsoft.Extensions.Options;

namespace ProducerOpenSky;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IOpenSkyClient _openSkyClient;
    private readonly IOpenSkyDataMapper _flightDataMapper;
    private readonly IKafkaProducerService _kafkaProducerService;
    private readonly IEventFailureRepository _eventFailureRepository;
    private readonly IOptions<OpenSkyOptions> _openSkyOptions;

    public Worker(
        ILogger<Worker> logger,
        IOpenSkyClient openSkyClient,
        IOpenSkyDataMapper flightDataMapper,
        IKafkaProducerService kafkaProducerService,
        IEventFailureRepository eventFailureRepository,
        IOptions<OpenSkyOptions> openSkyOptions
    )
    {
        _logger = logger;
        _openSkyClient = openSkyClient;
        _flightDataMapper = flightDataMapper;
        _kafkaProducerService = kafkaProducerService;
        _eventFailureRepository = eventFailureRepository;
        _openSkyOptions = openSkyOptions;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalSeconds = _openSkyOptions.Value.IngestionIntervalSeconds;
        if (intervalSeconds <= 0)
        {
            throw new InvalidOperationException("OpenSky:IngestionIntervalSeconds must be greater than zero.");
        }

        var interval = TimeSpan.FromSeconds(intervalSeconds);
        _logger.LogInformation("Worker initializing. Ingestion interval: 3 minutes.");

        using var timer = new PeriodicTimer(interval);

        try
        {
            await RunCycleAsync();

            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunCycleAsync();
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Cancellation requested.");
        }
        finally
        {
            _logger.LogInformation("Shutting down worker...");
        }
    }
    
    private async Task RunCycleAsync()
    {
        if (_eventFailureRepository.HasData())
        {
            _logger.LogInformation("Found {Count} failed messages in RocksDB. Triggering reprocessing...", _eventFailureRepository.GetAllMessageFailures().Count);
            ReprocessData();
            _kafkaProducerService.Flush(TimeSpan.FromSeconds(10));
        }

        await IngestDataAsync();
    }

    private async Task IngestDataAsync()
    {
        _logger.LogInformation("Initializing data ingestion...");

        try
        {
            var parameters = _openSkyOptions.Value.ToQueryDictionary();

            OpenSkyResponse response = await _openSkyClient.GetDataOpenSky(parameters);
            List<KafkaEvent> kafkaEvents = await _flightDataMapper.MapToKafkaEvents(response, parameters, _openSkyOptions.Value.OpenSkyTopic);

            var onSuccess = DeliveryHandlers.NoOp;
            var onError = (KafkaEvent e) =>
            {
                _eventFailureRepository.SaveMessageFailure($"{e.Topic}_{e.Key}_{DateTime.UtcNow.Ticks}", JsonSerializer.SerializeToUtf8Bytes(e));
                _logger.LogError("Failed to send message with key {key} to topic {topic}. Saved for reprocessing.", e.Key, e.Topic);
            };

            _kafkaProducerService.SendMessages(kafkaEvents, onSuccess, onError);

            _logger.LogInformation("Data ingestion completed. Processing new.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError("HTTP failure during ingestion (OpenSky API or Schema Registry unreachable): {Message}.", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError("Unexpected error during ingestion: {message}", ex.Message);
        }
    }

    private void ReprocessData()
    {
        var messageFailures = _eventFailureRepository.GetAllMessageFailures();

        _logger.LogInformation($"Reprocessing failed messages: {messageFailures.Count}...");

        if (messageFailures.Count == 0)
        {
            _logger.LogWarning("RocksDB is empty!");
            return;
        }

        foreach (var (rocksKey, messageValue) in messageFailures)
        {
            var onSuccess = (KafkaEvent e) =>
            {
                _eventFailureRepository.RemoveMessage(rocksKey);
            };

            var onError = (KafkaEvent e) =>
            {
                _logger.LogError($"""
                    Failed to send message with key {e.Key} to topic {e.Topic}. Message remains in RocksDB for reprocessing.
                """);
            };

            var kafkaEvent = new KafkaEvent();

            try
            {
                kafkaEvent = JsonSerializer.Deserialize<KafkaEvent>(messageValue);
                if (kafkaEvent == null)
                {
                    _logger.LogWarning($"Message with key {rocksKey} deserialized to null.");
                    _eventFailureRepository.RemoveMessage(rocksKey);
                    continue;
                }
            }
            catch (JsonException ex)
            {
                _logger.LogError($"Failed to deserialize message with key {rocksKey}: {ex.Message}");
                _eventFailureRepository.RemoveMessage(rocksKey);
                continue;
            }

            _kafkaProducerService.SendMessage(kafkaEvent, onSuccess, onError);
        }
    }

}
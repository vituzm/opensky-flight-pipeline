using Confluent.Kafka;
using Confluent.SchemaRegistry;
using Confluent.SchemaRegistry.Serdes;
using ConsumerOpenSky.Models;
using ConsumerOpenSky.Models.Config;
using Microsoft.Extensions.Options;

namespace ConsumerOpenSky;

public class Worker : BackgroundService
{
    private readonly IConsumer<string, byte[]> _consumer;
    private ProtobufDeserializer<FlightState> _protobufDeserializer;
    private readonly ILogger<Worker> _logger;
    private readonly IOptions<ConsumerWorkerConfig> _consumerWorkerOptions;
    private int _messagesRead = 1;

    public Worker(IConsumer<string, byte[]> consumer, ISchemaRegistryClient schemaRegistry, ILogger<Worker> logger, IOptions<ConsumerWorkerConfig> consumerWorkerOptions)
    {
        _consumer = consumer;
        _protobufDeserializer = new(schemaRegistry);
        _logger = logger;
        _consumerWorkerOptions = consumerWorkerOptions;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var topicName = _consumerWorkerOptions.Value.TopicName;
        _logger.LogInformation("Consumer initialization. Subscribing to {Topic}", topicName);

        _consumer.Subscribe(topicName);
        
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunConsumeCycleAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Cancellation requested.");
        }
        finally
        {
            _consumer.Close();
        }
    }

    protected async Task RunConsumeCycleAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = _consumer.Consume(cancellationToken);
            if (result == null)
                return;

            if (result.IsPartitionEOF)
            {
                _logger.LogInformation(
                    "End of partition! Topic: {Topic}, Partition: {Partition}, Offset: {Offset}",
                    result.Topic, result.Partition, result.Offset);
                return;
            }

            await HandleMessage(result, cancellationToken);

            _consumer.StoreOffset(result);
        }
        catch (ConsumeException ex) when (ex.Error.Code == ErrorCode.UnknownTopicOrPart)
        {
            _logger.LogWarning("Topic not available yet ({Reason}). Retrying in 5s...", ex.Error.Reason);
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }
        catch (ConsumeException ex)
        {
            _logger.LogError(ex, "Other Kafka consume error: {Reason}", ex.Error.Reason);
            throw;
        }
    }

    protected async Task HandleMessage(ConsumeResult<string, byte[]> result, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Mensagem recebida");

        var context = new SerializationContext(MessageComponentType.Value, result.Topic);

        FlightState flight = await _protobufDeserializer.DeserializeAsync(
            result.Message.Value,
            isNull: false,
            context
        );

        _logger.LogInformation(
            "[{Count}] Partition: {Partition} | Offset: {Offset} | ICAO24: {Icao24} | País: {OriginCountry}",
            _messagesRead,
            result.Partition.Value,
            result.Offset.Value,
            flight.Icao24,
            flight.OriginCountry);

        _messagesRead++;
    }
}

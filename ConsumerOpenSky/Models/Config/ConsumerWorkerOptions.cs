namespace ConsumerOpenSky.Models.Config;

public class ConsumerWorkerConfig
{
    public int ConsumerIntervalSeconds {get; set;} = 60;
    public string TopicName {get;set;} = "flight-data";
}
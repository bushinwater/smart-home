namespace SmartHome.Simulator;

// simple model of room: warms up while boiler runs, and loses heat towards the outside
public class Room
{
    private const double HeatingPerMinute = 0.5; // 0.5 celsius per minute while boiler is on
    private const double HeatLossPerMinute = 0.02; // 2% goes toward outside from inside

    public double Temperature { get; private set; } = 20.0;
    public double OutdoorTemperature { get; private set; } = 5.0;

    public void Update (TimeSpan elapsed, bool boilerOn)
    {
        var minutes = elapsed.TotalMinutes;

        if (boilerOn)
        {
            Temperature += HeatingPerMinute * minutes;
        }

        // the warmer the room is compered to outside, the faster it loses heat
        Temperature -= (Temperature - OutdoorTemperature) * HeatLossPerMinute * minutes;

        // Weather changes slowly: drift by up to +-0.1 C per minute, but stay between 0 and 10 °C
        OutdoorTemperature += (Random.Shared.NextDouble() - 0.5) * 0.2 * minutes;
        OutdoorTemperature = Math.Clamp(OutdoorTemperature, 0, 10);
    }
}
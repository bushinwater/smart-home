using System.Text.Json;

namespace SmartHome.Simulator;

// AC controlled by IR 
// IR is one-way: ESP32 only knows what it last sent, not what is AC doing
public class Climate
{
	public ClimateCommand? LastSent { get; private set; }
	// applies a "home/climate/send" payload
	// returns false and sends nothing if the command is not complete, valid state
	public bool Apply(string payload)
	{
		ClimateCommand? command;
		try
		{
			command = JsonSerializer.Deserialize<ClimateCommand>(payload, JsonSerializerOptions.Web);
		}
		catch (JsonException)
		{
			return false;
		}

		// always full state, like a real AC remote
		if (command is null || command.Power is null || command.Temperature is null) return false;
		if (command.Mode is not ("cool" or "heat" or "dry" or "fan" or "auto")) return false;
		if (command.Fan is not ("auto" or "low" or "medium" or "high")) return false;

		LastSent = command;
		return true;
	}

		public string ToJson() => JsonSerializer.Serialize(LastSent, JsonSerializerOptions.Web);
	
}

public record ClimateCommand(bool? Power, string? Mode, double? Temperature, string? Fan);
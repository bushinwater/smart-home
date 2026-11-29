using System.Text.Json;

namespace SmartHome.Simulator;

public class DoorLock
{
	// firmware decides how long does door stays open
	public static readonly TimeSpan PulseDuration = TimeSpan.FromSeconds(3);

	private string? lastRequestId;

	public bool IsUnlocked { get; private set; }

    // applies "home/lock/unlock" payload
	// returns command if the door is unlocked or null if the command was ignored
	public UnlockCommand? TryUnlock(string payload)
	{
		UnlockCommand? command;
		try
		{
			command = JsonSerializer.Deserialize<UnlockCommand>(payload, JsonSerializerOptions.Web);
		}
		catch (JsonException) { return null; }

		if (command is null || string.IsNullOrWhiteSpace(command.RequestId))
			return null;
		if (command.Source is not ("panel" or "mobile"))
			return null;

		// QoS 1 may deliver the same message twice: 1 request must never unlock twice
		if (command.RequestId == lastRequestId) 
			return null;

		// the door is already open, the running pulse will lock it again
		if (IsUnlocked)
			return null;

		lastRequestId = command.RequestId;
		IsUnlocked = true;
		return command;
	}

	// physical button next to the screen, unlocks even if the computer doesnt work, or it is turned off
	public bool TryUnlockLocally()
	{
		if (IsUnlocked) 
			return false;

		IsUnlocked = true;
		return true;
		// doesnt have the requestId and source check beacuse it doesn come from the networks, its physical
	}

	public void Lock() => IsUnlocked = false;
}

public record UnlockCommand(string? RequestId, string? Source);
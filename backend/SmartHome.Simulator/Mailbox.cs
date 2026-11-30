using System.Text.Json;

namespace SmartHome.Simulator;

public class Mailbox
{
    public bool HasMail { get; private set; }

    // simulates someone putting mail in, or taking it out
    public void Toggle() => HasMail = !HasMail;

    public string ToJson() => JsonSerializer.Serialize(new {hasMail = HasMail});
}

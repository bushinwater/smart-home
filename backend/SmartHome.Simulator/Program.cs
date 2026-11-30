using System.Diagnostics;
// credentials line in user-secrets
using System.Text.Json;
using SmartHome.Simulator;
using Microsoft.Extensions.Configuration;
using MQTTnet;
using MQTTnet.Protocol;

var config = new ConfigurationBuilder().AddUserSecrets<Program>().Build();

var username = config["Mqtt:Username"] ?? throw new InvalidOperationException("Mqtt: Username is not set in user-secrets");
var password = config["Mqtt:Password"] ?? throw new InvalidOperationException("Mqtt: Password is not set in user-secrets");

var factory = new MqttClientFactory();
using var client = factory.CreateMqttClient();

var statusTopic = "home/devices/esp32-main/status";
var heating = new Heating();
var room = new Room();
var doorLock = new DoorLock();
var climate = new Climate();
var mailbox = new Mailbox();
// last value the "sensor" measured; the thermostat and the command handler both use it
var lastIndoorTemperature = room.Temperature;

var options = new MqttClientOptionsBuilder()
    .WithTcpServer("localhost", 1883)
    .WithClientId("esp32-main")
    .WithCredentials(username, password)
    .WithCleanStart() // broker must not queue commands while we are offline
    // last will
    .WithWillTopic(statusTopic)
    .WithWillPayload(JsonSerializer.Serialize(new {online = false}))
    .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
    .WithWillRetain()
    .Build();

// Called by MQTTNet for every msg that arrives on a topic we subscribed
client.ApplicationMessageReceivedAsync += async e =>
{
    var topic = e.ApplicationMessage.Topic;
    var payload = e.ApplicationMessage.ConvertPayloadToString();
    Console.WriteLine($"Received {topic} {payload}");

    if (topic == "home/heating/set")
    {
        if (!heating.Apply(payload)) Console.WriteLine("Invalid heating command, ignored!");

        // react to the target right away
        heating.Update(lastIndoorTemperature);

        await PublishStateAsync("home/heating/state", heating.ToJson(), MqttQualityOfServiceLevel.AtLeastOnce);
    }
    else if (topic == "home/lock/unlock")
    {
        var command = doorLock.TryUnlock(payload);
        if (command is null)
        {
            Console.WriteLine("Unlock command ignored");
            return;
        }

        var unlocked = new {type = "unlocked", source = command.Source, requestId = command.RequestId};
        await PublishEventAsync("home/lock/event", JsonSerializer.Serialize(unlocked));

        // do not wait the pulse; the handler would block every other message for 3 seconds
        // returns Task so we do not wait it
        _ = RelockAfterPulseAsync();
    }
    else if (topic == "home/climate/send")
    {
        if (!climate.Apply(payload))
        {
            Console.WriteLine("Invalid climate command, ignored.");
            return;
        }
        // here the real ESP32 sends the IR signal, and reports it back
        await PublishStateAsync("home/climate/state", climate.ToJson(), MqttQualityOfServiceLevel.AtLeastOnce);
    }
};

// moved to a function
if (!await ConnectAndSubscribeAsync())
    return;

// ReadKey blocks its thread until a key is pressed, so the keys get a thread of their own
_ = Task.Run(HandleKeysAsync);
Console.WriteLine("Keys: U = unlock, T = talk, M = mail in/out, D = drop connection, F = faulty sensor");

var clock = Stopwatch.StartNew();
using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
do
{
    // forward by the real time that passed
    room.Update(clock.Elapsed, heating.BoilerOn);
    clock.Restart();

    // real sensor is never exact
    lastIndoorTemperature = Math.Round(room.Temperature + (Random.Shared.NextDouble() - 0.5) * 0.2, 1);

    var indoor = new
    {
        temperature = lastIndoorTemperature,
        humidity = Math.Round(40 + Random.Shared.NextDouble() * 10, 1)
    };
    await PublishStateAsync("home/sensors/indoor/state", JsonSerializer.Serialize(indoor), MqttQualityOfServiceLevel.AtMostOnce);

    var outdoor = new { temperature = Math.Round(room.OutdoorTemperature, 1) };
    await PublishStateAsync("home/sensors/outdoor/state", JsonSerializer.Serialize(outdoor), MqttQualityOfServiceLevel.AtMostOnce);

    // theromstat runs on the ESP32; publihs only when the boiler acutaly switches
    if (heating.Update(lastIndoorTemperature))
        await PublishStateAsync("home/heating/state", heating.ToJson(), MqttQualityOfServiceLevel.AtLeastOnce);
}
while (await timer.WaitForNextTickAsync());

async Task PublishStateAsync(string topic, string payload, MqttQualityOfServiceLevel qos)
{
    if (!client.IsConnected)
    {
        Console.WriteLine($"Offline, not sent: {topic}");
        return;
    }

    var message = new MqttApplicationMessageBuilder()
        .WithTopic(topic)
        .WithPayload(payload)
        .WithQualityOfServiceLevel(qos)
        .WithRetainFlag()
        .Build();

    await client.PublishAsync(message);
    Console.WriteLine($"Published {topic} {payload}");
}

// difference: without retainFlag, events happen once
async Task PublishEventAsync(string topic, string payload)
{
    if (!client.IsConnected)
    {
        Console.WriteLine($"Offline, not sent: {topic}");
        return;
    }

    var message = new MqttApplicationMessageBuilder()
        .WithTopic(topic)
        .WithPayload(payload)
        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
        .Build();

    await client.PublishAsync(message);
    Console.WriteLine($"Published {topic} {payload}");
}

// function that locks after impulse
async Task RelockAfterPulseAsync()
{ 
    await Task.Delay(DoorLock.PulseDuration);
    doorLock.Lock();
    await PublishEventAsync("home/lock/event", JsonSerializer.Serialize(new { type = "locked" }));
}

// keys on kekyboard play as physical buttons
async Task HandleKeysAsync()
{
    while (true)
    {
        var key = Console.ReadKey(intercept: true).Key;

        if (key == ConsoleKey.U)
        {
            if (!doorLock.TryUnlockLocally())
            {
                Console.WriteLine("Door is already unlocked.");
                continue;
            }

            // the relay is already on, the backend is only told about it
            await PublishEventAsync("home/lock/event", JsonSerializer.Serialize(new { type = "unlocked", source = "button" }));
            _ = RelockAfterPulseAsync();
        }
        else if (key == ConsoleKey.T)
        {
            await PublishEventAsync("home/panel/button/event", JsonSerializer.Serialize(new { button = "talk" }));
        }
        else if (key == ConsoleKey.M)
        {
            mailbox.Toggle();
            await PublishStateAsync("home/mailbox/state", mailbox.ToJson(), MqttQualityOfServiceLevel.AtLeastOnce);

            var type = mailbox.HasMail ? "mailArrived" : "mailCollected";
            await PublishEventAsync("home/mailbox/event", JsonSerializer.Serialize(new { type })); // short for type = type
        }
        else if (key == ConsoleKey.D)
        {
            if (!client.IsConnected) continue;

            // ask the broker to publish our last will, as if the wifi has dropped
            var disconnect = new MqttClientDisconnectOptionsBuilder()
                .WithReason(MqttClientDisconnectOptionsReason.DisconnectWithWillMessage)
                .Build();

            await client.DisconnectAsync(disconnect);
            Console.WriteLine("Connection dropped, reconnecting in 10 seconds.");

            // do no await: the keys must keep working while we are offline
            _ = ReconnectLaterAsync();
        }
        else if (key == ConsoleKey.F)
        {
            // temperature sensor reports -127 when its cable is cut for example, so the backend must not belive it
            var faulty = new { temperature = -127.0 };
            await PublishStateAsync("home/sensors/outdoor/state", JsonSerializer.Serialize(faulty), MqttQualityOfServiceLevel.AtMostOnce);
        }
    }
}

// connects, subs and announces our state, called at startup and every reconnect
async Task<bool> ConnectAndSubscribeAsync()
{
    // ConnectAsync does not throw when the broker refuses us, so check the result
    var result = await client.ConnectAsync(options);
    if (result.ResultCode != MqttClientConnectResultCode.Success)
    {
        Console.WriteLine($"Broker refused the connection: {result.ResultCode}");
        return false;
    }
    Console.WriteLine("Connected to MQTT broker.");

    // clean start forgets the subs so we do it after every connection
    await client.SubscribeAsync("home/heating/set", MqttQualityOfServiceLevel.AtLeastOnce);
    Console.WriteLine("Subscribed to home/heating/set");
    await client.SubscribeAsync("home/lock/unlock", MqttQualityOfServiceLevel.AtLeastOnce);
    Console.WriteLine("Subscribed to home/lock/unlock");
    await client.SubscribeAsync("home/climate/send", MqttQualityOfServiceLevel.AtLeastOnce);
    Console.WriteLine("Subscribed to home/climate/send");

    // tell everyone we are online (retained, so it also replaces the Lass Will "ofline"
    var status = JsonSerializer.Serialize(new { online = true, firmware = "0.1.0" });
    await PublishStateAsync(statusTopic, status, MqttQualityOfServiceLevel.AtLeastOnce);
    await PublishStateAsync("home/heating/state", heating.ToJson(), MqttQualityOfServiceLevel.AtLeastOnce);
    await PublishStateAsync("home/mailbox/state", mailbox.ToJson(), MqttQualityOfServiceLevel.AtLeastOnce);
    return true;
}

// like a real ESP32 when the wifi comes back
async Task ReconnectLaterAsync()
{
    await Task.Delay(TimeSpan.FromSeconds(10));
    await ConnectAndSubscribeAsync();
    // we dont need result true/false, beacuse if the connection fails ConnectAndSubscribeAsync prints out why
}
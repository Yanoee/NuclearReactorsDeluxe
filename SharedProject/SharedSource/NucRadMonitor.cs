using Barotrauma;
using Barotrauma.Items.Components;

namespace NuclearReactorsDeluxe;

// Area radiation monitor: a Geiger tube on the wall. It reads the room (gamma plus contamination), not the core,
// lights its beacon and sounds its horn above the setpoint, and puts both on wires.
public partial class NucRadMonitor : ItemComponent
{
    [Editable, Serialize(1f, IsPropertySaveable.Yes, description: "Alarm setpoint, mSv/h.")]
    public float AlarmLevel { get; set; }

    // Read by the beacon light's conditional.
    [Serialize(false, IsPropertySaveable.No)]
    public bool Alarm { get; set; }

    public float Rate { get; private set; }
    float timer;

    public NucRadMonitor(Item item, ContentXElement element) : base(item, element)
    {
        IsActive = true;
        InitProjSpecific();
    }

    partial void InitProjSpecific();

    public override void Update(float deltaTime, Camera cam)
    {
        Tick(deltaTime);
        if ((timer -= deltaTime) > 0f) { return; }
        timer = 0.5f;
        Rate = Radiation.AmbientAt(item.WorldPosition, item.CurrentHull);
        bool alarm = Rate >= AlarmLevel || Alarm && Rate > AlarmLevel * 0.8f;  // clears 20 % below the setpoint, so it doesn't chatter
        if (alarm && !Alarm) { AlarmStarted(); }
        Alarm = alarm;
        if (!Net.IsClient)
        {
            item.SendSignal(((int)(Rate * 1000f)).ToString(), "rate_out");
            item.SendSignal(Alarm ? "1" : "0", "alarm_out");
        }
    }

    partial void AlarmStarted();

    partial void Tick(float deltaTime);
}

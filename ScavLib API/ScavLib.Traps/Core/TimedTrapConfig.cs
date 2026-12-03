using System;
using ScavLib.world;
using UnityEngine;

namespace TrapLib;

/// <summary>Configures a placeable trap with an authority-owned timer.</summary>
public sealed class TimedTrapConfig
{
    public string Id;
    public string Name;
    public Sprite Sprite;
    public Sprite ArmedSprite;
    public Sprite RecoverySprite;
    public PlaceableSurface Surfaces = PlaceableSurface.Floor;
    public PlaceableTrapTrigger Triggers = PlaceableTrapTrigger.Contact;
    public Vector2 ContactArea = new Vector2(1f, .65f);
    public float DelaySeconds = .5f;
    public bool Rearm;
    public float RecoverySeconds;
    public bool DisarmOnUse;
    public string UsePrompt = "Trigger";
    public float UseReach = 3f;

    /// <summary>Filters newly entering contacts on the world authority.</summary>
    public Func<Limb, bool> ContactFilter;

    /// <summary>Runs once when the authority arms the trap. Scripted triggers may omit an actor.</summary>
    public Action<PlacedWorldObject, Body> OnArmed;

    /// <summary>Runs once on the authority after the timer expires.</summary>
    public Action<PlacedWorldObject> OnElapsed;

    /// <summary>Runs once on the authority after a successful disarm.</summary>
    public Action<PlacedWorldObject> OnDisarmed;
}

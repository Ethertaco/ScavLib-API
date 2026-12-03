using TrapLib.MP;
using TrapLib.Utilities;
using UnityEngine;

namespace TrapLib;

/// <summary>
/// Base for explosive traps. Explosion is mandatory; trigger, fuse, zone and
/// burst are all optional — disable by leaving the corresponding config fields null / 0.
/// </summary>
public abstract class ExplosiveTrapBase : TrapBase
{
    public float timeSincePressed;
    protected bool _pressed, _detonated;

    private static GameObject _cachedDustBig;
    private Collider2D[] _cachedColliders;

    private static GameObject DustBigPrefab
    {
        get
        {
            if (_cachedDustBig == null)
                _cachedDustBig = Resources.Load<GameObject>("DustBig");
            return _cachedDustBig;
        }
    }

    protected ExplosiveTrapConfig ExpConfig => (ExplosiveTrapConfig)Config;

    protected override void Update()
    {
        base.Update();
        if (Config == null || MPSync.IsClient) return;

        if (!_detonated)
            ExpConfig.CustomTrigger?.Invoke(this);

        if (_pressed && !_detonated)
        {
            timeSincePressed += Time.deltaTime;
            ExpConfig.OnFuseUpdate?.Invoke(this, timeSincePressed, ExpConfig.FuseTime);
            if (timeSincePressed > ExpConfig.FuseTime)
                Detonate();
        }
    }

    // Default collision trigger (skipped when CustomTrigger is set)

    protected virtual void OnCollisionEnter2D(Collision2D collision)
    {
        if (Config == null || MPSync.IsClient) return;
        if (ExpConfig.CustomTrigger != null) return;
        if (_pressed || _detonated) return;

        if (ExpConfig.TriggerFilter != null)
        {
            if (!ExpConfig.TriggerFilter(collision)) return;
        }
        else
        {
            // Standard filter: requires a dynamic rigidbody with sufficient mass nearby.
            if (!collision.collider.attachedRigidbody || collision.collider.attachedRigidbody.isKinematic)
            {
                // Fallback: ragdolled players have kinematic/joint-driven limbs that fail
                // the standard check. Detect player limbs directly so traps still trigger.
                if (!IsPlayerLimbCollision(collision))
                    return;
            }
            else if (collision.collider.attachedRigidbody.mass < 0.5f)
            {
                if (!IsPlayerLimbCollision(collision))
                    return;
            }
            if (PlayerCamera.main?.body == null) return;
            if (Vector2.Distance(transform.position, PlayerCamera.main.body.transform.position) > 50f) return;
        }

        Trigger();
    }

    private static bool IsPlayerLimbCollision(Collision2D collision)
    {
        var limb = Body.LimbFromObject(collision.collider.gameObject, collision.GetContact(0).point);
        return limb != null && limb.body != null;
    }

    /// <summary>
    /// Arms the fuse on the world authority and resolves it immediately when its duration is zero.
    /// </summary>
    public void Trigger()
    {
        if (_pressed || _detonated || MPSync.IsClient) return;
        _pressed = true;

        if (ExpConfig.FuseTime > 0f && !string.IsNullOrEmpty(ExpConfig.FuseSound))
            Sound.Play(ExpConfig.FuseSound, transform.position);

        if (_sr != null && ExpConfig.PressedSprite != null)
            _sr.sprite = ExpConfig.PressedSprite;

        ExpConfig.OnTriggered?.Invoke(this);

        if (ExpConfig.FuseTime <= 0f)
            Detonate();
    }

    /// <summary>Executes the trap's native game effect on the world authority.</summary>
    protected virtual void Detonate()
    {
        if (_detonated || MPSync.IsClient) return;
        _detonated = true;

        Vector3 center = transform.position;

        // Disable our colliders so CreateExplosion's OverlapCircleAll doesn't find
        // our Static Rigidbody2D and try to set velocity on it.
        if (_cachedColliders == null)
            _cachedColliders = GetComponentsInChildren<Collider2D>();
        foreach (var c in _cachedColliders)
            c.enabled = false;

        ExpConfig.CreateZone?.Invoke(center, ExpConfig);
        SpawnFogParticles(center, ExpConfig.ExplosionRange, ExpConfig.FogColor);

        if (ExpConfig.ExplosionParams != null)
        {
            WorldGeneration.CreateExplosion(TrapExplosion.Copy(ExpConfig.ExplosionParams,
                center + Vector3.up, ExpConfig.ExplosionRange));
        }

        ApplyBlast(center);
        ExpConfig.OnBurst?.Invoke(center, ExpConfig);

        _build.health = 0f;
        Object.Destroy(gameObject);
    }

    // Blast (direct-hit burst zone)

    /// <summary>
    /// If <see cref="ExplosiveTrapConfig.BlastRadius"/> &gt; 0, iterates all bodies
    /// within that radius and calls <see cref="ApplyBlastDebuff"/> on each.
    /// Override ApplyBlastDebuff to define the effect.
    /// </summary>
    protected virtual void ApplyBlast(Vector3 center)
    {
        float r = ExpConfig.BlastRadius;
        if (r <= 0f) return;

        float rSqr = r * r;
        foreach (var body in MPSync.AllPlayerBodies)
        {
            if (body == null) continue;
            if (((Vector2)(body.transform.position - center)).sqrMagnitude < rSqr)
                ApplyBlastDebuff(body);
        }
    }

    /// <summary>
    /// Called per body within <see cref="ExplosiveTrapConfig.BlastRadius"/> at detonation.
    /// Override to apply burst debuffs (damage, slow, sickness, etc.). Server only.
    /// </summary>
    protected virtual void ApplyBlastDebuff(Body body) { }

    // Non-detonated destruction

    protected override void OnDestroy()
    {
        if (Config == null) { base.OnDestroy(); return; }
        if (!_destroyed || _detonated) { base.OnDestroy(); return; }
        // OnDestroyedWithoutDetonation runs on all instances so clients see the
        // visual effect (zone fog). Zone damage (ApplyEffect) is server-only.
        ExpConfig.OnDestroyedWithoutDetonation?.Invoke(this, transform.position);
        base.OnDestroy();
    }

    // Shared visual helpers

    protected static void SpawnFogParticles(Vector3 center, float radius, Color tint)
    {
        var dustBig = DustBigPrefab;
        if (dustBig == null)
        {
            TrapLibPlugin.Log?.LogWarning("[ExplosiveTrapBase] Failed to load resource: DustBig");
            return;
        }

        for (int i = 0; i < 12; i++)
        {
            float angle = i * 30f * Mathf.Deg2Rad;
            var offset = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            var go = Object.Instantiate(dustBig, center + offset, Quaternion.identity);
            if (go != null)
            {
                var sr = go.GetComponent<SpriteRenderer>();
                if (sr != null) sr.color = tint;
                Object.Destroy(go, 5f);
            }
        }

        var burst = Object.Instantiate(dustBig, center, Quaternion.identity);
        if (burst != null)
        {
            var sr = burst.GetComponent<SpriteRenderer>();
            if (sr != null) sr.color = tint;
            Object.Destroy(burst, 5f);
        }
    }
}

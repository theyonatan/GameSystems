using UnityEngine;

public class cc_ExtensionKnockback : MonoBehaviour, Knockbackable, IPlayerBehavior
{
    [Header("Impact")]
    [SerializeField] private float mass = 3f;
    [SerializeField] private float impactDecay = 5f;
    [SerializeField] private float minImpactMagnitude = 0.2f;

    private CharacterController cc;
    private Vector3 impact = Vector3.zero;
    public bool IsKnockedBack => impact.magnitude > minImpactMagnitude;
    public void ClearImpact() => impact = Vector3.zero;
    public float LastImpactTime { get; private set; } = float.NegativeInfinity;
    
    public void AwakePlayer()
    {
        cc = GetComponent<CharacterController>();
    }

    public void UpdatePlayer()
    {
        if (!cc)
            cc = GetComponent<CharacterController>();
        if (!cc) return;
        
        // Apply injected motion (same way cc_fpState does)
        if (IsKnockedBack)
            cc.Move(impact * Time.deltaTime);
        DecayImpact();
    }

    // A non-controlling replica can track the same impulse without moving its controller.
    public void DecayImpact() => impact = Vector3.Lerp(impact, Vector3.zero, impactDecay * Time.deltaTime);

    /// <summary>
    /// Launch up works with any CC
    /// </summary>
    /// <param name="attackingPosition">Where the attacker is, inverse that is the direction of the knockback.</param>
    /// <param name="kncokbackForce">how strong up to push notice the mass I recommend using 3 with Decay 5</param>
    /// <param name="launchAngle">angle from front (0) to upward straight (1) I think front is 0 but not 100%</param>
    public void ApplyKnockback(Vector3 attackingPosition, float kncokbackForce = 0f, float launchAngle = 0f)
    {
        if (kncokbackForce > 0f) LastImpactTime = Time.time;
        AccumulateImpact(attackingPosition, kncokbackForce, launchAngle);
        Debug.Log("Took Knockback!");
    }

    public void AccumulateImpact(Vector3 attackingPosition, float force, float launchAngle)
    {
        // Direction away from attacker
        Vector3 dir = transform.position - attackingPosition;
        dir.y = 0f;

        if (dir.sqrMagnitude < 0.001f)
            dir = -transform.forward;
        else
            dir.Normalize();

        dir.y = launchAngle;

        dir.Normalize();

        if (dir.y < 0)
            dir.y = -dir.y;

        impact += dir * force / mass;
    }
}

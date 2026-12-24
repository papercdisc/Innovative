using System.Collections.Generic;
using System.Collections;
using UnityEngine;

public class KnifeProjectile : MonoBehaviour
{
    [Header("References")]
    public PlayerKnifeInventory PlayerInventory;
    Rigidbody rb;
    Collider col;
    Vector3 velocity;

    [Header("VFX")]
    public GameObject vfxPrefab;

    [Header("Properties")]
    public Vector3 moveDir;
    public float projSpeed = 10f;
    public float turnSpeed = 10f;
    public float projDamage = 10f;
    public float lifetime = 10; // determined by PlayerCombatFP

    [Header("Arc")]
    [SerializeField, Range(0, 1.5f), Tooltip("The higher the value, the more pronounced the arc")] 
    float gravityScale = 0.5f; 
    [SerializeField, Tooltip("Adds vertical tilt to launch direction (compensates for arc)")] 
    float upwardBias = 0.1f;

    [Header("Retrieval Properties")]
    [SerializeField] float retrieveSpeed = 20f;
    [SerializeField] float leadAmount = 1.2f;     // >1 = wider swing / overshoot
    [SerializeField] float minLead = 2f;          // keeps a curve when knife is beside/behind the ray
    Vector3 retrieveStart; // starting position for bezier curve
    float retrieveT; // time tracking for bezier curve
    float retrieveLength;

    // HashSet is like a list but cannot have duplicate items + items don't have an index
    // its also faster at pulling up items than .Contains is
    // useful in this instance because we just need to know if enemies have been hit or not
    HashSet<EnemyHealth> enemiesHitOnRetrieve = new HashSet<EnemyHealth>();

    // === state tracking ===
    KnifeProjState state = KnifeProjState.InFlight;
    public KnifeProjState State => state;
    
    // === Temp References ===
    EnemyHealth stuckEnemy;
    Transform returnTarget;

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    private void Awake()
    {
        col = GetComponent<Collider>();
        col.isTrigger = true;
        rb = GetComponent<Rigidbody>();
        rb.useGravity = false; // custom gravity scaling is used        
    }
    void Start()
    {
        transform.rotation = Quaternion.LookRotation(moveDir);
        
        if (state != KnifeProjState.InFlight) return; // in case moving is unneccessary

        Vector3 launchDir = (moveDir + Vector3.up * upwardBias).normalized;
        velocity = launchDir * projSpeed;
        rb.linearVelocity = velocity;
    }

    // Update is called once per frame
    void Update()
    {
        if(state == KnifeProjState.CanPickup)
        {
            lifetime -= Time.deltaTime;

            if(lifetime <= 0)
            {
                QuickReturnToPlayer();
            }
        }
    }
    private void FixedUpdate()
    {
        if (state == KnifeProjState.InFlight) // arc trajectory
        {
            velocity += Physics.gravity * gravityScale * Time.fixedDeltaTime;
            rb.linearVelocity = velocity;

            // keep the blade pointing along its path so it noses down as it falls
            transform.rotation = Quaternion.LookRotation(velocity);

            HandleCollision();
        }
        if(state == KnifeProjState.Retrieving) // straight 
        {

            //Vector3 toTarget = returnTarget.position - transform.position;
            //float rotateAmount = Vector3.Cross(transform.forward, toTarget.normalized).y; // get the angle between the knife's forward direction and the target direction

            //rb.angularVelocity = new Vector3(0, - rotateAmount * turnSpeed, 0); // rotate towards target
            //rb.linearVelocity = toTarget.normalized * retrieveSpeed; // move in direction to target

            //if (rb.linearVelocity.sqrMagnitude > 0.01f) // if moving, face move direction
            //    transform.rotation = Quaternion.LookRotation(rb.linearVelocity);


            RetrieveUpdate();
        }
    }

    public void QuickReturnToPlayer()
    {
        if(PlayerCombatFP.Instance != null) // Legacy script (to be phased out)
        { 
            if (PlayerCombatFP.Instance.SpawnedKnives.Remove(this)) // if this knife was in the list + is removeable from it
            {
                PlayerCombatFP.Instance.AddKnife(1);
            }
        }
        else if(PlayerInventory != null)
        {
            if (PlayerInventory.SpawnedKnives.Remove(this))
            {
                PlayerInventory.AddKnifeToInventory(1);
            }
        }

        Destroy(this.gameObject);
    }
    public void SetRetrieving(Transform target)
    {
        state = KnifeProjState.Retrieving;
        returnTarget = target;

        if (stuckEnemy != null) UnstickEnemy();

        rb.isKinematic = false;
        col.isTrigger = true; // when retrieving, we don't want collision.

        // set initial curve-related variables
        retrieveStart = transform.position;
        retrieveT = 0f;
        retrieveLength = Vector3.Distance(retrieveStart, target.position) * 1.2f; // rough arc length (unreasonable to calculate exact length every frame, so its just an estimate)
    }
    void RetrieveUpdate()
    {
        Transform cam = Camera.main.transform;
        Vector3 p0 = retrieveStart;
        Vector3 p2 = returnTarget.position;           // live, so the player can keep moving
        Vector3 fwd = cam.forward;

        float along = Mathf.Max(Vector3.Dot(p0 - p2, fwd), minLead) * leadAmount;
        Vector3 p1 = p2 + fwd * along; // p1 is the knife's position projected on the camera's forward vector

        retrieveT = Mathf.Min(1f, retrieveT + retrieveSpeed * Time.fixedDeltaTime / retrieveLength); // calculate progress along the curve based on speed and estimated length
        float t = retrieveT;

        Vector3 pos = (1 - t) * (1 - t) * p0 + 2 * (1 - t) * t * p1 + t * t * p2; // based on bezier curve formula: B(t) = (1-t)²·P0 + 2(1-t)t·P1 + t²·P2
        Vector3 tangent = 2 * (1 - t) * (p1 - p0) + 2 * t * (p2 - p1);

        rb.linearVelocity = (pos - rb.position) / Time.fixedDeltaTime; // keeps trigger events working
        if (tangent.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.LookRotation(tangent);
    }

    private void OnTriggerEnter(Collider other)
    {
        if (state != KnifeProjState.Retrieving) return;

        if (other.gameObject.GetComponent<PlayerHealth>())
        {
            PlayerCombatFP.Instance.OnRetrievingKnifeHitPlayer(this);
            return; //ignore player collision
        }

        EnemyHealth enemy = other.gameObject.GetComponentInParent<EnemyHealth>();
        if (enemy && enemy != stuckEnemy) // equivalent to (enemy != null)
        {
            PierceEnemy(enemy, 1.35f);
            Instantiate(vfxPrefab, other.transform.position, Quaternion.LookRotation(other.transform.forward), this.gameObject.transform);

            return;
        }
    }

    void HandleCollision()
    {
        // pre-emptive raycast to see if the knife is about to hit something (length should be equal to the distance it will travel this frame)
        // this proactive approach will make the knife less likely to pass through objects, especially at high speeds.
        if (state != KnifeProjState.InFlight) return;

        Ray ray = new Ray(transform.position, rb.linearVelocity.normalized);
        RaycastHit hit;
        
        if (Physics.SphereCast(ray, 0.03f, out hit, (rb.linearVelocity.magnitude - 0.1f) * Time.fixedDeltaTime)) // if the raycast hits something in the distance it will travel this frame
        {
            // Handle the collision
            if(hit.collider.gameObject.GetComponent<PlayerHealth>()) return; //ignore player collision)

            EnemyHealth enemyHealth = hit.collider.gameObject.GetComponentInParent<EnemyHealth>();
            if(enemyHealth)
            {
                StickToEnemy(enemyHealth, hit);
                return;
            }
            else
            {
                state = KnifeProjState.CanPickup;
                rb.isKinematic = true;
                col.isTrigger = false;
            }
        }
    }

    void UnstickEnemy()
    {
        this.gameObject.transform.SetParent(null);
        stuckEnemy.OnDeath.RemoveListener(QuickReturnToPlayer);
    }
    void StickToEnemy(EnemyHealth enemyHealth, RaycastHit hit)
    {
        Instantiate(vfxPrefab, hit.point, Quaternion.LookRotation(hit.normal), this.gameObject.transform);
        
        if(hit.collider.gameObject.GetComponent<HeadTag>())
        {
            enemyHealth.TakeDamage(projDamage * 1.5f); // headshot damage
        }
        else
        {
            enemyHealth.TakeDamage(projDamage); // self explanatory
        }

        state = KnifeProjState.InEnemy;
        rb.isKinematic = true; // stop moving

        if (!enemyHealth.isDead) // if, after doing damage, enemy is still alive, subscribe to OnDeath event 
        {
            this.gameObject.transform.SetParent(hit.collider.gameObject.transform);
            stuckEnemy = enemyHealth;
            stuckEnemy.OnDeath.AddListener(QuickReturnToPlayer);
        }
        else QuickReturnToPlayer();
    }
    void PierceEnemy(EnemyHealth enemy, float dmgMulti = 1)
    {
        if (!enemiesHitOnRetrieve.Add(enemy)) return;

        enemy.TakeDamage(projDamage * dmgMulti);
    }
}

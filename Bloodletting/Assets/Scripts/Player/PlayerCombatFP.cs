using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Knife throwing mechanic:
/// - throw knife while aiming (RMB) and pressing LMB
/// - have a few knives in inventory (can pick up more, up to maximum)
/// - knife is discarded after throwing, and can be picked up again
/// - knife is automatically picked up upon a headshot kill
/// </summary>
public class PlayerCombatFP : MonoBehaviour
{
    #region Singleton
    public static PlayerCombatFP Instance { get; private set; }
    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this.gameObject);
        }
        else
        {
            Instance = this;
        }
    }
    #endregion
    // ~~~
    #region References
    [Header("References")]
    [SerializeField] private Transform knifeSpawnPoint;
    [SerializeField] private GameObject knifePrefab;
    [SerializeField] private Transform chestHeight;
    public GameObject vfxPrefab;
    PlayerInputSubscription_FPS getInput;
    PlayerHealth health;
    EnemyHealth pendingFinisherEnemy;
    KnifeProjectile pendingFinisherKnife;
    #endregion
    // ~~~
    #region Player Preferences
    [field: Header("Player Preferences")]
    [field: SerializeField, Tooltip("Switch between hold for ADS and a toggle. Hold for ADS is default.")] 
    public bool toggleADSMode { get; private set; } = false;
    #endregion
    // ~~~
    #region Combat Settings
    [field: Header("Combat Settings")]
    [field: SerializeField] public HeldKnifeState knifeState {get; private set; }
    [field: SerializeField] public float atkCD { get; private set; } = 0.5f;
    [field: SerializeField, Tooltip("The amount of time an attack input is buffered before it expires.")] public float atkBuffer { get; private set; } = 0.2f;
    [field: SerializeField] public float maxKnifeLifetime { get; private set; } = 10;
    float atkBufferCounter = 0; // note: different from cooldown, this is a buffer that allows to queue an attack
                                // basically, every time the input is pressed, the buffer counter acts like an expiring ticket.
                                // Once the "ticket" expires, the input is no longer valid, and cannot be consumed for an attack.
                                // this allows for attacks to be queued up if the cooldown is still active, but close to expiring.
                                // (explaining it here before i forget cause its a little confusing)
    float atkHoldTime = 0f;
    bool canAttack = true; // if the player is allowed to attack (not on cooldown)
    #endregion
    // ~~~
    #region Knife Retrieval Settings
    [Header("Knife Retrieval")]
    [SerializeField] private float retrieveRange = 25f;
    [SerializeField] private float closeRetrieveRange = 5f;
    [SerializeField] private float finisherDamage = 60f;
    [SerializeField] private float overhealthFinisherDMGMultiplier = 1.5f; // multiplier for finisher damage based on current overhealth
    [SerializeField] private float retrieveFinisherRange = 5f; // range for unique enemy finisher retrieval 
    [SerializeField, Range(1f, 30f), Tooltip("Half-angle of FOV cone for retrieving knives.")] private float retrieveAngle = 8f;
    [SerializeField] private LayerMask obstructionMask;
    float retrieveBuffer = 0.2f;
    float retrieveBufferCounter = 0f;
    bool finisherPending = false;

    #endregion
    // ~~~
    #region Knife Tracking / Inventory Settings
    [field: Header("Knife Tracking")]
    [field: SerializeField] public List<KnifeProjectile> SpawnedKnives { get; private set; } = new List<KnifeProjectile>();
    [field: SerializeField] public int maxKnives {get; private set; } = 1 ;
    [field: SerializeField] public int heldKnives {get; private set; } = 0;
    #endregion
    // ~~~
    [field: Header("Health-Related Retrieval Settings")]
    [field: SerializeField] public bool EnableHPKnives { get; private set; }
    readonly Dictionary<KnifeProjectile, Coroutine> healQTEs = new();
    int activeSlows;
    [SerializeField] private bool healQTEEnabled = true; // if the player is allowed to enter a QTE state when aiming at a knife travelling toward them
    [SerializeField, Range(1f, 45f)] private float healQTEAngle = 15f;
    [SerializeField] private float healQTERange = 3f; // the range at which time is slowed when aiming at a knife travelling toward the player
    [SerializeField] private float QTETimeScale = 0.2f; // the time scale when aiming at a knife travelling toward the player
    [SerializeField] private float timeSlowDuration = 1f;
    [SerializeField] private float knifeSelfHealAmnt = 10;
    [SerializeField] private float knifeSelfDamageAmnt = 10;
    [SerializeField] private float finisherSelfHealAmnt = 20;
    [SerializeField] private float finisherSelfDamageAmnt = 20;
    [SerializeField] private float finisherSelfDamageHPThreshold = 0.6f;
    // ~~~
    #region Event System
    [Header("Events")]
    public UnityEvent<int> OnKnifeCountChanged;
    public UnityEvent<bool> OnADS;
    public UnityEvent OnKnifeThrown;
    public UnityEvent OnFinisher;
    public UnityEvent OnHQTESuccess;
    #endregion

    private void Start()
    {
        getInput = PlayerInputSubscription_FPS.Instance;
        health = PlayerHealth.Instance;
    }

    private void Update()
    {
        //ADSInputHandler();
        //AttackInputHandler();
        AttackInputHoldRelease();
        RetrieveInputHandler();

        TryAttack();
        if(healQTEEnabled && EnableHPKnives)
        { 
            HandleHealQTE(); 
        }
        TryRetrieve();
    }

    #region Input Handlers
    private void ADSInputHandler()
    {
        bool adsInputThisFrame = getInput.ADSPressedThisFrame;
        bool adsInputHeld = getInput.ADSHeld;

        // === PARSE ADS INPUT (depending on input preference) ===
        if (toggleADSMode) // handle inputs for toggle
        {
            if (adsInputThisFrame) { knifeState = (knifeState == HeldKnifeState.Aiming) ? HeldKnifeState.Melee : HeldKnifeState.Aiming; }
        }
        else // handle inputs for held ADS
        {
            if(adsInputHeld) { knifeState = HeldKnifeState.Aiming;}
            else { knifeState = HeldKnifeState.Melee;}
        }

        if(heldKnives > 0) OnADS?.Invoke(knifeState == HeldKnifeState.Aiming);
    }
    private void AttackInputHandler()
    {
        // separate atk input buffer ticket & hold time tracking
        if(getInput.AttackPressedThisFrame) { atkHoldTime = 0f; } // reset on click
        else if (getInput.AttackHeld) { atkHoldTime += Time.deltaTime; } // increment while held
        else { atkHoldTime = 0f; } // reset if not held

        bool holdingPastTicket = getInput.AttackHeld && atkHoldTime > (atkBuffer); // only count as held if button is held past buffer ticket time

        if (getInput.AttackPressedThisFrame || holdingPastTicket)
        {
            atkBufferCounter = atkBuffer; // reset buffer ticket
        }
        else if (atkBufferCounter > 0)
        {
            atkBufferCounter -= Time.deltaTime; // decrement buffer ticket
        }
    }

    private void AttackInputHoldRelease()
    {
        if(heldKnives <= 0) { knifeState = HeldKnifeState.Melee; OnADS?.Invoke(false); return; } // if no knives, force melee state

        if (getInput.AttackPressedThisFrame) // consider ADS state if player has knives + is pressing and holding attack input
        {
            knifeState = HeldKnifeState.Aiming;
            OnADS?.Invoke(true);
            atkHoldTime = 0f;
            //health.TakeDamage(knifeSelfDamageAmnt);
        }
        else if (getInput.AttackHeld) { atkHoldTime += Time.deltaTime; } // increment while held
        else if(getInput.AttackReleasedThisFrame) {
            atkBufferCounter = atkBuffer; // reset buffer ticket
            atkHoldTime = 0f; 
            OnADS?.Invoke(false);
        }

        if (atkBufferCounter > 0)
        {
            atkBufferCounter -= Time.deltaTime; // decrement buffer ticket
        }
    }
    private void RetrieveInputHandler()
    {
        // recieve pickup input (less complex than attack cause holding does nothing different)
        if(getInput.RetrievePressedThisFrame)
        {
            retrieveBufferCounter = retrieveBuffer;
        }
        else if (retrieveBufferCounter > 0)
        {
            retrieveBufferCounter -= Time.deltaTime;
        }
    }
    #endregion

    #region Attack Functionality
    private void TryAttack() // actually execute attack if conditions are met (called in FixedUpdate to avoid frame rate issues)
    {
        if (heldKnives <= 0) { return; }
        if (atkBufferCounter <= 0 || !canAttack) { return; }

        canAttack = false;
        atkBufferCounter = 0;

        if (knifeState == HeldKnifeState.Aiming)
        { 
            // assuming all conditions are met, throw the knife
            // 1. Instantiate the knife prefab at the spawn point
            // 2. Set velocity of the knife to the player's orientation (child object) * throw force
            // 3. Decrease heldKnives and store the thrown knife in a list for potential pickup later

            OnKnifeThrown?.Invoke(); // invoke event to trigger HUD animation
            heldKnives--; // decrease held knives
            OnKnifeCountChanged?.Invoke(heldKnives); // invoke event to update UI

            // find trajectory
            Ray ray = Camera.main.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f)); // shoot from center of screen
            RaycastHit hit;

            Vector3 targetPoint;
            if (Physics.Raycast(ray, out hit))
            {
                targetPoint = hit.point;
            }
            else targetPoint = ray.GetPoint(75);

            Vector3 dir = targetPoint - knifeSpawnPoint.position;

            KnifeProjectile knife = Instantiate(knifePrefab, knifeSpawnPoint.position, Quaternion.identity).GetComponent<KnifeProjectile>();
            //Debug.Log($"Assigning lifetime: {maxKnifeLifetime}");
            knife.lifetime = maxKnifeLifetime;
            knife.moveDir = dir;

            SpawnedKnives.Add(knife);

            //Debug.Log("Throwing knife"); 
        }
        else if (knifeState == HeldKnifeState.Melee)
        { 
            // assuming all conditions are met, perform melee attack
            // 1. Play melee animation
            // 2. Check for enemies in range and apply damage

            //Debug.Log("Melee attack"); 
        }

        Invoke(nameof(ResetAtk), atkCD); // reset attack after cooldown)
    }
    void ResetAtk()
    {
        canAttack = true;
    }
    #endregion

    #region Retrieveal & Finisher Functionality
    private void TryRetrieve()
    {
        if (retrieveBufferCounter <= 0) return;

        retrieveBufferCounter = 0;

        // input only goes through if the player is aiming at/near a knife
        KnifeProjectile knifeToRetrieve = FindKnifeInView();
        if (knifeToRetrieve == null) return;

        // depending on proximity to knife + if its in an enemy, do different things
        Vector3 toKnife = knifeToRetrieve.transform.position - Camera.main.transform.position;
        float dist = toKnife.magnitude;

        EnemyHealth enemy = knifeToRetrieve.GetComponentInParent<EnemyHealth>();
        if(enemy)
        {
            // if in an enemy + close to knife, perform special attack (+bonus damage) and retrieve knife
            if(IsInFinisherRange(knifeToRetrieve))
            {
                finisherPending = true;
                pendingFinisherEnemy = enemy;
                Vector3 vfxSpawn = knifeToRetrieve.transform.position;

                Instantiate(vfxPrefab, vfxSpawn, Quaternion.LookRotation(transform.forward), this.gameObject.transform);

                knifeToRetrieve.QuickReturnToPlayer();
                
                OnFinisher?.Invoke(); // start finisher animation
            }
            else // normal retrieve
            {
                float damageToTake = knifeToRetrieve.projDamage * 0.75f; // take 75% of the knife's damage if retrieving from an enemy

                if(enemy.currentHealth - damageToTake <= 0) // if the enemy would die from this damage, make sure to check for knives other than the one being retrieved and return them to the player as well
                {
                    KnifeProjectile[] otherStuckKnives = enemy.GetComponentsInChildren<KnifeProjectile>();
                    foreach (KnifeProjectile knife in otherStuckKnives)
                    {
                        if (knife != knifeToRetrieve) // don't destroy the knife being retrieved, only the others
                        {
                            knife.SetRetrieving(chestHeight);
                        }
                    }
                }

                enemy.TakeDamage(damageToTake);

                knifeToRetrieve.SetRetrieving(chestHeight);
            }
        }
        else // not in an enemy
        {
            if (dist < closeRetrieveRange) knifeToRetrieve.QuickReturnToPlayer();
            else knifeToRetrieve.SetRetrieving(chestHeight);
        }
    }

    public void ResolveFinisher()
    {
        if (!finisherPending) return;
        finisherPending = false;

        EnemyHealth enemy = pendingFinisherEnemy;

        pendingFinisherEnemy = null;

        if (enemy != null && !enemy.isDead) { 
            float damageToTake = finisherDamage + (health.currentOverhealth * overhealthFinisherDMGMultiplier);
            if (enemy.currentHealth - damageToTake <= 0) // if the enemy would die from this damage, make sure to check for remaining knives and return them to the player as well
            {
                KnifeProjectile[] otherStuckKnives = enemy.GetComponentsInChildren<KnifeProjectile>();
                foreach (KnifeProjectile knife in otherStuckKnives)
                {
                    knife.QuickReturnToPlayer();
                }
            }

            enemy.TakeDamage(damageToTake);
        }
        
        if(health.enableLayeredHPBar)
        {
            if (health.IsBelowHealthThreshold(finisherSelfDamageHPThreshold))
            {
                health.TakeDamage(-finisherSelfHealAmnt);
            }
            else
            {
                if (health.currentOverhealth > 0)
                {
                    health.ClearOverhealth();
                }
                else health.TakeDamage(finisherSelfDamageAmnt);
            }
        }
        else
        {
            if(health.currentHealth > health.maxHealth * .5f)
            {
                float damageToTake = health.currentHealth - (health.maxHealth * .5f); // if above 50%, damage to match
                health.TakeDamage(damageToTake);
            }
            else if(health.currentHealth < health.maxHealth * .5f) // if below 50%, heal to match
            {
                float damageToTake =  (health.maxHealth * .5f) - health.currentHealth;
                health.TakeDamage(-(damageToTake));
            }
        }
        //if (knife != null) knife.QuickReturnToPlayer();
    }
    public bool IsInFinisherRange(KnifeProjectile knife)
    {
        if (knife == null || knife.State != KnifeProjState.InEnemy) return false; // only continue if stuck to an enemy

        EnemyHealth enemy = knife.GetComponentInParent<EnemyHealth>();
        if (enemy == null || enemy.isDead) return false; // only continue if the enemy actually exists

        float dist = Vector3.Distance(Camera.main.transform.position, knife.transform.position);
        return dist < retrieveFinisherRange;
    }
    private KnifeProjectile FindKnifeInView()
    {
        Transform cam = Camera.main.transform;
        float minDot = Mathf.Cos(retrieveAngle * Mathf.Deg2Rad); // minimum COS for knives to be considered within view

        KnifeProjectile bestMatch = null;
        float bestDot = minDot;

        foreach (KnifeProjectile knife in SpawnedKnives)
        {
            if (knife == null) continue;
            bool retrieveable = knife.State == KnifeProjState.CanPickup || knife.State == KnifeProjState.InEnemy;
            if (!retrieveable) continue; // skip this knife if neither are true

            Vector3 toKnife = knife.transform.position - cam.position; // direction + mag to knife
            float dist = toKnife.magnitude; // distance as float
            if (dist > retrieveRange) continue; // ignore if outside of (distance) range

            float dot = Vector3.Dot(cam.forward, toKnife.normalized);
            if (dot < bestDot) continue; // ignore if outside cone, or worse than current best

            // check if in LOS (allow hitting the knife itself, since it may be stuck in a wall)
            if (Physics.Linecast(cam.position, knife.transform.position, out RaycastHit hit, obstructionMask)
                && hit.transform != knife.transform) continue;

            bestMatch = knife;
            bestDot = dot;
        }

        //Debug.Log("Best Match is: " + bestMatch);
        return bestMatch;
    }
    #endregion
    #region Heal QTE Functionality
    // HEAL QTE BREAKDOWN
    // 1. Once a knife in retrieving state is within range (reference point is the camera), time slows down to QTETimeScale
    // 2. If the player is aiming at the knife, and presses the retrieve button, the knife is retrieved and a portion of health is restored
    // 2.a. If the player does not press the retrieve button in time, the knife will hit the player and deal damage (make sure to enable player collision while in retrieval state in knife script)
    //      (The knife is still retrieved in this instance, but the player takes damage instead of healing.)
    void HandleHealQTE()
    {
        // 1. start a QTE for any retrieving knife that just entered range
        Collider[] hits = Physics.OverlapSphere(chestHeight.position, healQTERange);
        foreach (Collider c in hits)
        {
            KnifeProjectile knife = c.GetComponent<KnifeProjectile>();
            if (knife == null || knife.State != KnifeProjState.Retrieving) continue;
            if (healQTEs.ContainsKey(knife)) continue;

            healQTEs[knife] = StartCoroutine(HealQTECoroutine(knife));
        }

        // 2. let the player retrieve one
        if (healQTEs.Count > 0 && retrieveBufferCounter > 0)
        {
            retrieveBufferCounter = 0;
            KnifeProjectile target = FindHealKnifeInView();
            if (target != null) ResolveHealQTE(target, success: true);
        }
    }

    IEnumerator HealQTECoroutine(KnifeProjectile knife)
    {
        BeginSlow();
        yield return new WaitForSecondsRealtime(timeSlowDuration);

        // player didn't act in time
        ResolveHealQTE(knife, success: false, calledFromCoroutine: true);
    }

    void ResolveHealQTE(KnifeProjectile knife, bool success, bool calledFromCoroutine = false)
    {
        if (!healQTEs.Remove(knife, out Coroutine co)) return; // already resolved

        if (!calledFromCoroutine) StopCoroutine(co); // don't stop a coroutine from inside itself
        EndSlow();

        if (success)
        {
            health.TakeDamage(-knifeSelfHealAmnt); // negative = heal 
            OnHQTESuccess?.Invoke();
        }
        else health.TakeDamage(knifeSelfDamageAmnt);

        if (knife != null) knife.QuickReturnToPlayer();
    }

    KnifeProjectile FindHealKnifeInView()
    {
        Transform cam = Camera.main.transform;
        float bestDot = Mathf.Cos(healQTEAngle * Mathf.Deg2Rad);
        KnifeProjectile best = null;

        foreach (var knife in healQTEs.Keys) // read-only loop, mutate after
        {
            if (knife == null) continue;
            if (knife.State != KnifeProjState.Retrieving) continue; // redundant maybe?
            float dot = Vector3.Dot(cam.forward, (knife.transform.position - cam.position).normalized);
            if (dot > bestDot) { bestDot = dot; best = knife; }
        }
        return best;
    }
    public void OnRetrievingKnifeHitPlayer(KnifeProjectile knife)
    {
        ResolveHealQTE(knife, false);
    }

    void BeginSlow() { activeSlows++; Time.timeScale = QTETimeScale; }
    void EndSlow() { activeSlows = Mathf.Max(0, activeSlows - 1); if (activeSlows == 0) Time.timeScale = 1f; }
#endregion

    public void AddKnife(int amount)
    {
        heldKnives = Mathf.Clamp(heldKnives + amount, 0, maxKnives);
        OnKnifeCountChanged?.Invoke(heldKnives); // invoke event to update UI
    }
}
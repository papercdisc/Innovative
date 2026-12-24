using UnityEngine;
using UnityEngine.UIElements;

public class PlayerMovement3D : MonoBehaviour
{
    public static PlayerMovement3D Instance { get; private set; }
    void Awake()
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

    // References ~~~
    Rigidbody rb;
    [SerializeField] Transform orientation; // NOT parent object, but the child object. serves as a reference point for movement direction
    PlayerInputSubscription_FPS getInput;
    // ~~~~~~~~~~~~~~

    [SerializeField] LayerMask mask;

    [Header("Movement Settings")]
    public float moveSpeed ;
    public float maxMoveSpeed = 5f;
    public float acceleration = 6f;
    public float deceleration = 6f;

    Vector3 moveDir;
    float yRot; // to be used for rotation updates from the camera script down the line

    // Jumping and Falling Mechanics ~~~
    bool isGrounded = true; // if player is on ground
    bool canJump = true; // if jump is not on cooldown
    
    float jumpCD;
    float jumpBuffer = 0.2f; // time window to queue jump input before landing
    float jumpBufferCounter = 0;

    [Header("Jump Settings")]
    [SerializeField] float jumpForce = 5f;

    [Tooltip("Affects gravity during the jump ascent. 1 acts as the baseline, values above 1 increase gravity, values below 1 decrease gravity.")]
    [SerializeField] AnimationCurve gravityRise;
    [Tooltip("Affects gravity during the jump descent. 1 acts as the baseline, values above 1 increase gravity, values below 1 decrease gravity.")]
    [SerializeField] AnimationCurve gravityFall;

    [SerializeField] float maxFallSpeed;
    Vector3 storedJumpDir;
    float storedMoveSpeed;
    Quaternion storedYawRot; // yaw rotation last frame
    float launchVel;

    private void Start()
    {
        rb = GetComponent<Rigidbody>();
        rb.freezeRotation = true;
        getInput = PlayerInputSubscription_FPS.Instance;
    }

    private void Update()
    {
        CheckGrounded();
        JumpHandler();
    }

    private void FixedUpdate()
    {
        MovePlayer();
        ExecuteJump();
        HandleJumpGravity();
    }

    private void MovePlayer()
    {
        Quaternion yawRot = Quaternion.Euler(0f, FirstPersonCam.Instance.Yaw, 0f); // get the camera yaw to calculate current facing direction
        Vector3 input = new Vector3(getInput.MoveInput.x, 0f, getInput.MoveInput.y);

        float moveSpeedMultiplier = input.magnitude > 0.1f ? acceleration : deceleration; // if there is any directional input, accelerate, otherwise decelerate
        float targetSpeed = input.magnitude > 0.1f ? maxMoveSpeed : 0f; // if there is any directional input, target speed is maxMoveSpeed, otherwise target speed is 0
        float currentSpeed = new Vector3(rb.linearVelocity.x, 0f, rb.linearVelocity.z).magnitude; // current horizontal speed

        moveSpeed = Mathf.Lerp(currentSpeed, targetSpeed, moveSpeedMultiplier * Time.fixedDeltaTime); // smoothly interpolate between current speed and target speed based on acceleration/deceleration

        Vector3 newVel = yawRot * input.normalized * moveSpeed; // calculate new velocity based on direction and speed

        rb.linearVelocity = newVel + new Vector3(0, rb.linearVelocity.y, 0); // maintain the current y velocity (gravity)
    }

    private void JumpHandler() // handle inputs and cooldown
    {
        // === INPUT HANDLING ===
        bool wantsToJump = getInput.JumpPressedThisFrame || getInput.JumpHeld;

        if (wantsToJump) // if jump input is pressed
        {
            jumpBufferCounter = jumpBuffer; // reset jump buffer counter
        }
        else if(jumpBufferCounter > 0) // if jump input is not pressed but buffer is still active
        {
            jumpBufferCounter -= Time.deltaTime; // decrement buffer counter
        }
    }

    private void ExecuteJump() // execute jump if conditions are met
    {
        if (jumpBufferCounter <= 0 || !isGrounded || !canJump) return;

        // ~~~ reset flags ~~~
        jumpBufferCounter = 0; // consume jump
        canJump = false;

        // ~~~ apply jump force ~~~
        rb.linearVelocity = new Vector3(rb.linearVelocity.x, 0f, rb.linearVelocity.z); // reset y velocity to 0 before applying jump force
        storedJumpDir = rb.linearVelocity.normalized; 
        storedMoveSpeed = rb.linearVelocity.magnitude; 

        rb.AddForce((Vector3.up * jumpForce), ForceMode.Impulse);
        launchVel = rb.linearVelocity.y; // store the launch velocity for gravity calculations

        // === COOLDOWN HANDLING ===
        Invoke(nameof(ResetJump), jumpCD); // reset jump availability after cooldown
    }

    private void HandleJumpGravity() // AI Assisted using Claude
    {
        if (isGrounded) return;

        float velY = rb.linearVelocity.y; // current y velocity

        Quaternion yawRot = Quaternion.Euler(0f, FirstPersonCam.Instance.Yaw, 0f); // get the camera yaw to calculate current facing direction
        Vector3 input = new Vector3(getInput.MoveInput.x, 0f, getInput.MoveInput.y);
        if(input.magnitude > 0.1f) // if there is any directional input, update the stored jump direction to allow for slight adjustments in-air based on player input
        {
            // gradually turn jump towards input dir * camera yaw
            Vector3 desiredDir = (yawRot * input).normalized;
            Vector3 currentDir = storedJumpDir;
            float turnRate = 2.5f; // how quickly to turn towards the desired direction

            if(getInput.MoveInput.y != 0)  // linear vs spherical interploation based on whether the player is moving forward/backward or strafing
            {
                storedJumpDir = Vector3.Lerp(currentDir, desiredDir, (turnRate * 4) * Time.fixedDeltaTime); 

            }
            else
            {
                storedJumpDir = Vector3.Slerp(currentDir, desiredDir, turnRate * Time.fixedDeltaTime);
            }

            storedMoveSpeed = moveSpeed;
        }
        // want to allow for gradual adjustment of direction based on camera's forward direction (but not full control)

        Vector3 dirToMove = new Vector3(storedJumpDir.x * storedMoveSpeed, velY, storedJumpDir.z * storedMoveSpeed); // preserve momentum in the stored jump direction while allowing for slight adjustments based on input
        
        rb.linearVelocity = dirToMove;

        if (velY > 0) // rising
        {
            float t = launchVel > 0 ? velY / launchVel : 0; // normalize the current y velocity to a value between 0 and 1 based on the launch velocity
            float multiplier = gravityRise.Evaluate(t); // evaluate the gravity multiplier based on the normalized value
            rb.linearVelocity += Vector3.up * Physics.gravity.y * (multiplier - 1) * Time.fixedDeltaTime; // apply the gravity multiplier to the current y velocity
        }
        else if (velY < 0) // falling
        {
            float t = Mathf.Clamp01(-velY / maxFallSpeed); // normalize the current y velocity to a value between 0 and 1 based on the max fall speed
                                                           // put simply, give the proper range of 0-1 for the gravity curve to evaluate
                                                           // the gravity multiplier to be applied is based on this current normalized y velocity
            float multiplier = gravityFall.Evaluate(t); // evaluate the gravity multiplier based on the normalized value
            rb.linearVelocity += Vector3.up * Physics.gravity.y * (multiplier - 1) * Time.fixedDeltaTime; // apply the gravity multiplier to the current y velocity
        }
    }

    void CheckGrounded()
    {
        Vector3 rayOrigin = transform.position + Vector3.up * 0.1f; // slightly above the player's position just in case
        isGrounded = Physics.Raycast(rayOrigin, Vector3.down, 0.3f, mask);

        Ray[] diagonalChecks = new Ray[] {
            new Ray (rayOrigin, (Vector3.down + Vector3.forward).normalized), // 45 degree downward diagonal (for checking steep slopes)
            new Ray (rayOrigin, (Vector3.down - Vector3.forward).normalized),
            new Ray (rayOrigin, (Vector3.down + Vector3.right).normalized),
            new Ray (rayOrigin, (Vector3.down - Vector3.right).normalized)
        };

        if(!isGrounded) // if not considered grounded, check diagonals
        {
            foreach (Ray ray in diagonalChecks)
            {
                if (Physics.Raycast(ray, 0.3f, mask))
                {
                    isGrounded = true;
                    break;
                }
            }
        }
    }
    // check for wall (but only if player is not grounded)

    void ResetJump()
    {
        canJump = true;
    }

    public void SetYaw(float newYRot) => yRot = newYRot; // update the y rotation based on camera rotation
}

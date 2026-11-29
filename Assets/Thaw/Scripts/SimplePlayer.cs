using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(CharacterController))]
public class SimplePlayer : MonoBehaviour
{
    [Header("Movement")]
    public float moveSpeed = 8f;
    public float gravity = -20f;

    [Header("Jump")]
    public float jumpForce = 10f;

    [Header("Look")]
    [Tooltip("Mouse sensitivity. 0.02 = low, 0.05 = medium, 0.1 = high")]
    public float lookSpeed = 0.02f;
    public float pitchMin = -80f;
    public float pitchMax = 80f;

    private float pitch = 0f;
    private Vector3 velocity;
    private CharacterController controller;
    private Camera cam;
    private Mouse mouse;
    private Keyboard keyboard;

    void Start()
    {
        controller = GetComponent<CharacterController>();
        cam = GetComponentInChildren<Camera>();
        if (cam == null) cam = Camera.main;

        if (cam != null)
        {
            pitch = cam.transform.localEulerAngles.x;
            if (pitch > 180f) pitch -= 360f;
        }

        mouse = Mouse.current;
        keyboard = Keyboard.current;
        Cursor.lockState = CursorLockMode.Locked;
    }

    void Update()
    {
        if (mouse == null || keyboard == null) return;

        // === Mouse Look ===
        Vector2 delta = mouse.delta.ReadValue();
        float mx = delta.x * lookSpeed;
        float my = delta.y * lookSpeed;

        transform.Rotate(0f, mx, 0f);

        pitch -= my;
        pitch = Mathf.Clamp(pitch, pitchMin, pitchMax);

        if (cam != null)
            cam.transform.localEulerAngles = new Vector3(pitch, 0f, 0f);

        // === Movement ===
        Vector3 input = Vector3.zero;
        if (keyboard.wKey.isPressed) input += transform.forward;
        if (keyboard.sKey.isPressed) input -= transform.forward;
        if (keyboard.aKey.isPressed) input -= transform.right;
        if (keyboard.dKey.isPressed) input += transform.right;

        input.y = 0f;
        if (input.sqrMagnitude > 1f) input.Normalize();

        Vector3 motion = input * moveSpeed;

        // Надёжная проверка земли: SphereCast вниз на чуть больше чем skinWidth
        bool grounded = controller.isGrounded ||
            Physics.SphereCast(transform.position + Vector3.up * 0.1f,
                controller.radius, Vector3.down, out _, 0.25f);

        if (grounded && velocity.y < 0f)
            velocity.y = -1f;
        else
            velocity.y += gravity * Time.deltaTime;

        if (grounded && keyboard.spaceKey.wasPressedThisFrame)
            velocity.y = jumpForce;

        motion.y = velocity.y;
        controller.Move(motion * Time.deltaTime);
    }
}

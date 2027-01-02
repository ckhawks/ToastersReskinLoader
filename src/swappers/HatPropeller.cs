using UnityEngine;

namespace ToasterReskinLoader.swappers
{
    /// <summary>Turns a hat's propeller about its stem, faster the faster the wearer goes.</summary>
    public class HatPropeller : MonoBehaviour
    {
        private const float IdleDegrees = 200f;
        private const float DegreesPerMetre = 130f;
        private const float MostDegrees = 1600f;
        private const float SpinUp = 2f;
        private const float TeleportSpeed = 60f;

        private Vector3 _was;
        private float _turning = IdleDegrees;

        private void OnEnable() => _was = transform.position;

        private void Update()
        {
            if (Time.deltaTime <= 0f) return;
            float speed = (transform.position - _was).magnitude / Time.deltaTime;
            _was = transform.position;
            float wanted = speed > TeleportSpeed ? _turning : Mathf.Min(IdleDegrees + speed * DegreesPerMetre, MostDegrees);
            _turning = Mathf.Lerp(_turning, wanted, 1f - Mathf.Exp(-SpinUp * Time.deltaTime));
            transform.Rotate(0f, 0f, _turning * Time.deltaTime, Space.Self);
        }
    }
}

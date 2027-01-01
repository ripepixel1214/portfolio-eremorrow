using UnityEngine;

namespace Eremorrow.Presentation.Characters
{
    /// <summary>시각 오브젝트가 카메라 평면과 나란하도록 회전시킨다</summary>
    [DisallowMultipleComponent]
    public sealed class CameraFacingBillboard : MonoBehaviour
    {
        [SerializeField] private Camera targetCamera;

        internal Camera TargetCamera => targetCamera;

        /// <summary>빌보드가 따를 카메라를 지정한다</summary>
        public void SetTargetCamera(Camera camera)
        {
            targetCamera = camera;
        }

        private void OnEnable()
        {
            ResolveCamera();
        }

        private void LateUpdate()
        {
            if (targetCamera == null)
                ResolveCamera();

            if (targetCamera != null)
                transform.rotation = targetCamera.transform.rotation;
        }

        private void ResolveCamera()
        {
            if (targetCamera == null)
                targetCamera = Camera.main;
        }
    }
}

using UnityEngine;

public class PlayerHeadUI : MonoBehaviour
{
    private Camera mainCam;

    void Start()
    {
        // Mencari Main Camera secara otomatis saat player di-spawn
        mainCam = Camera.main;

        // Opsional: Otomatis mengisi slot Event Camera pada Canvas
        Canvas canvas = GetComponent<Canvas>();
        if (canvas != null && mainCam != null)
        {
            canvas.worldCamera = mainCam;
        }
    }

    void LateUpdate()
    {
        // Antisipasi jika kamera belum siap atau berganti saat runtime
        if (mainCam == null)
        {
            mainCam = Camera.main;
            if (mainCam == null) return;
        }

        // Membuat UI selalu menghadap kamera dengan rapi
        transform.rotation = mainCam.transform.rotation;
    }
}

using UnityEngine;

public class BulletTracer : MonoBehaviour
{

    [SerializeField] float speed = 10f;
    public float distance;
    public Vector3 direction;
    Vector3 startPos;
    float totalTravel;

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        startPos = transform.position;
    }

    // Update is called once per frame
    void Update()
    {
        totalTravel += speed * Time.deltaTime;
        if(totalTravel < distance)
        {
            transform.position += speed * Time.deltaTime * direction;
        }
        else
        {
            transform.position = startPos + distance * direction;
            Destroy(gameObject, 0.1f);
        }
        
    }

}

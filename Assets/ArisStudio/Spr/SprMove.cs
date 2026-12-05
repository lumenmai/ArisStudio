using System;
using System.Collections;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class SprMove : MonoBehaviour
    {
        public GameObject sprBase;

        //Move
        private float moveX, moveY, distanceX;
        private float moveXSpeed, moveYSpeed;
        private bool xMoving, yMoving;

        //Shake
        private float oXPosition, oYPosition;
        private float shakeTimeX;
        private float shakeTimeY;
        private float shakeXa, shakeYa;
        private float shakeXh, shakeYh;
        private float shakeXt, shakeYt;
        private bool xShaking, yShaking;

        //CloseUp
        private float characterWorldHeight = 30.12f;
        private bool isCloseUp;
        private float appliedCloseDeltaY;

        //Slide
        private Coroutine slideCoroutine;

        private void OnDisable()
        {
            StopSlideCoroutine();
            xMoving = false;
        }

        private Transform GetTargetTransform()
        {
            return sprBase != null ? sprBase.transform : transform;
        }

        private void StopSlideCoroutine()
        {
            if (slideCoroutine != null)
            {
                StopCoroutine(slideCoroutine);
                slideCoroutine = null;
            }
        }

        private void Update()
        {
            if (xMoving)
            {
                if (Mathf.Abs(moveX - sprBase.transform.localPosition.x) <= 0.1f)
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(moveX, sbLp.y, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                    xMoving = false;
                }
                else
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = Vector3.MoveTowards(sbLp, new Vector3(moveX, sbLp.y, sbLp.z),
                        moveXSpeed * Mathf.Sin(Time.deltaTime * Mathf.PI * Mathf.Abs(moveX - sbLp.x) / distanceX));
                    sprBase.transform.localPosition = sbLp;
                }
            }

            if (yMoving)
            {
                if (Mathf.Abs(moveY - sprBase.transform.localPosition.y) <= 0.1f)
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(sbLp.x, moveY, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                    yMoving = false;
                }
                else
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = Vector3.MoveTowards(sbLp, new Vector3(sbLp.x, moveY, sbLp.z), moveYSpeed * Time.deltaTime);
                    sprBase.transform.localPosition = sbLp;
                }
            }

            if (xShaking)
            {
                shakeTimeX += Time.deltaTime;
                if (shakeTimeX * shakeXa > shakeXt)
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(oXPosition, sbLp.y, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                    shakeXa = 0;
                    shakeXh = 0;
                    shakeTimeX = 0;
                    xShaking = false;
                }
                else
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(Mathf.Sin(shakeTimeX * Mathf.PI * shakeXa) * shakeXh + oXPosition, sbLp.y, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                }
            }

            if (yShaking)
            {
                shakeTimeY += Time.deltaTime;
                if (shakeTimeY * shakeYa > shakeYt)
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(sbLp.x, oYPosition, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                    shakeYa = 0;
                    shakeYh = 0;
                    shakeTimeY = 0;
                    yShaking = false;
                }
                else
                {
                    var sbLp = sprBase.transform.localPosition;
                    sbLp = new Vector3(sbLp.x, Mathf.Sin(shakeTimeY * Mathf.PI * shakeYa) * shakeYh + oYPosition, sbLp.z);
                    sprBase.transform.localPosition = sbLp;
                }
            }
        }

        public float GetX()
        {
            return GetTargetTransform().localPosition.x;
        }

        public void SetX(float x)
        {
            StopSlideCoroutine();
            xMoving = false;
            var tf = GetTargetTransform();
            var sbLp = tf.localPosition;
            sbLp = new Vector3(x, sbLp.y, sbLp.z);
            tf.localPosition = sbLp;
        }

        public void SetY(float y)
        {
            var sbLp = sprBase.transform.localPosition;
            sbLp = new Vector3(sbLp.x, y, sbLp.z);
            sprBase.transform.localPosition = sbLp;
        }

        public void SetZ(float z)
        {
            var sbLp = sprBase.transform.localPosition;
            sbLp = new Vector3(sbLp.x, sbLp.y, -z);
            sprBase.transform.localPosition = sbLp;
        }

        public void Move2X(float x, float speed)
        {
            StopSlideCoroutine();
            moveX = x;
            distanceX = Mathf.Abs(moveX - GetTargetTransform().localPosition.x);
            moveXSpeed = speed;
            xMoving = true;
        }

        public void SlideInFromSide(bool fromRight, float targetX, float speed = 35f)
        {
            StopSlideCoroutine();
            xMoving = false;

            var startX = fromRight ? 22f : -22f;
            var tf = GetTargetTransform();
            var pos = tf.localPosition;
            tf.localPosition = new Vector3(startX, pos.y, pos.z);

            if (!gameObject.activeInHierarchy)
            {
                tf.localPosition = new Vector3(targetX, pos.y, pos.z);
                return;
            }

            slideCoroutine = StartCoroutine(SlideHorizontalCoroutine(targetX, speed, null));
        }

        public void SlideOutToSide(bool toRight, Action onComplete = null, float speed = 35f)
        {
            StopSlideCoroutine();
            xMoving = false;

            var endX = toRight ? 22f : -22f;
            var tf = GetTargetTransform();

            if (!gameObject.activeInHierarchy)
            {
                var pos = tf.localPosition;
                tf.localPosition = new Vector3(endX, pos.y, pos.z);
                onComplete?.Invoke();
                return;
            }

            slideCoroutine = StartCoroutine(SlideHorizontalCoroutine(endX, speed, onComplete));
        }

        private IEnumerator SlideHorizontalCoroutine(float targetX, float speed, Action onComplete)
        {
            var tf = GetTargetTransform();
            if (speed > 0f && !Mathf.Approximately(tf.localPosition.x, targetX))
            {
                while (true)
                {
                    yield return null;
                    var pos = tf.localPosition;
                    var nextX = Mathf.MoveTowards(pos.x, targetX, speed * Time.deltaTime);
                    tf.localPosition = new Vector3(nextX, pos.y, pos.z);
                    if (Mathf.Approximately(nextX, targetX))
                    {
                        break;
                    }
                }
            }

            var finalPos = tf.localPosition;
            tf.localPosition = new Vector3(targetX, finalPos.y, finalPos.z);
            slideCoroutine = null;
            onComplete?.Invoke();
        }

        public void Move2Y(float y, float speed)
        {
            moveY = y;
            moveYSpeed = speed;
            yMoving = true;
        }

        public void SetCharacterWorldHeight(float heightWorld)
        {
            if (heightWorld > 1f)
            {
                characterWorldHeight = heightWorld;
            }
        }

        public void Close()
        {
            if (isCloseUp) return;

            appliedCloseDeltaY = Mathf.Clamp(0.25f * characterWorldHeight, 5.5f, 9.5f);
            var pos = sprBase.transform.localPosition;
            sprBase.transform.localScale = new Vector3(1.5f, 1.5f, 1f);
            sprBase.transform.localPosition = new Vector3(pos.x, pos.y - appliedCloseDeltaY, pos.z);
            isCloseUp = true;
        }

        public void Back()
        {
            sprBase.transform.localScale = Vector3.one;
            if (!isCloseUp) return;

            var pos = sprBase.transform.localPosition;
            sprBase.transform.localPosition = new Vector3(pos.x, pos.y + appliedCloseDeltaY, pos.z);
            isCloseUp = false;
        }

        public void ShakeX(float xa, float xh, float xt)
        {
            shakeXa = xa;
            shakeXh = xh * 0.2f;
            shakeXt = xt;
            oXPosition = sprBase.transform.localPosition.x;
            xShaking = true;
        }

        public void ShakeY(float ya, float yh, float yt)
        {
            shakeYa = ya;
            shakeYh = yh * 0.4f;
            shakeYt = yt;
            oYPosition = sprBase.transform.localPosition.y;
            yShaking = true;
        }
    }
}
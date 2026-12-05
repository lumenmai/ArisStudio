using System;
using System.Collections.Generic;
using System.Linq;
using Spine.Unity;
using UnityEngine;

namespace ArisStudio.Spr
{
    public class SprState : MonoBehaviour
    {
        private SkeletonAnimation sa;
        private MaterialPropertyBlock mpb;
        private MeshRenderer md;

        private CharState cs;

        //EyeClose
        private bool isEyeClose;
        private float closeTimer;
        private float nextBlinkInterval;
        private string eyeCloseName;
        private const float MinBlinkInterval = 3.5f;
        private const float MaxBlinkInterval = 4.5f;
        private const float DoubleBlinkChance = 0.35f;
        private const float DoubleBlinkGap = 0.05f;

        //Show, Hide
        private float showTimer, hideTimer;
        private const float ChangeShowTime = 1.0f;
        private const float ChangeHideTime = 0.6f;

        private bool showing, hiding;

        private bool isSpr;

        public bool IsComm { get; set; }

        private static readonly int FillPhase = Shader.PropertyToID("_FillPhase");
        private static readonly int Color1 = Shader.PropertyToID("_Color");

        // Update is called once per frame
        private void Update()
        {
            if (isEyeClose)
            {
                closeTimer += Time.deltaTime;
                if (closeTimer >= nextBlinkInterval)
                {
                    var firstBlink = sa.AnimationState.AddAnimation(1, eyeCloseName, false, 0);
                    if (UnityEngine.Random.value < DoubleBlinkChance)
                    {
                        float secondDelay = firstBlink?.Animation != null
                            ? firstBlink.Animation.Duration + DoubleBlinkGap
                            : DoubleBlinkGap;
                        sa.AnimationState.AddAnimation(1, eyeCloseName, false, secondDelay);
                    }

                    ResetBlinkTimer();
                }
            }

            if (showing)
            {
                showTimer += Time.deltaTime;
                if (showTimer >= ChangeShowTime)
                {
                    showTimer = 0;
                    if (IsComm)
                    {
                        md.material.SetColor(Color1, new Color(1, 1, 1, 1));
                    }
                    else
                    {
                        mpb.SetFloat(FillPhase, 0);
                        md.SetPropertyBlock(mpb);
                    }

                    showing = false;
                }
                else
                {
                    if (IsComm)
                    {
                        md.material.SetColor(Color1, new Color(1, 1, 1, showTimer / ChangeShowTime));
                    }
                    else
                    {
                        mpb.SetFloat(FillPhase, 1 - showTimer / ChangeShowTime);
                        md.SetPropertyBlock(mpb);
                    }
                }
            }

            else if (hiding)
            {
                hideTimer += Time.deltaTime;
                if (hideTimer >= ChangeHideTime)
                {
                    hideTimer = 0;
                    if (IsComm)
                    {
                        md.material.SetColor(Color1, new Color(1, 1, 1, 0));
                    }
                    else
                    {
                        mpb.SetFloat(FillPhase, 1);
                        md.SetPropertyBlock(mpb);
                    }

                    hiding = false;
                    sa.gameObject.SetActive(false);
                }
                else
                {
                    if (IsComm)
                    {
                        md.material.SetColor(Color1, new Color(1, 1, 1, 1 - hideTimer / ChangeHideTime));
                    }
                    else
                    {
                        mpb.SetFloat(FillPhase, hideTimer / ChangeHideTime);
                        md.SetPropertyBlock(mpb);
                    }
                }
            }
        }

        private void ResetBlinkTimer()
        {
            closeTimer = 0f;
            nextBlinkInterval = UnityEngine.Random.Range(MinBlinkInterval, MaxBlinkInterval);
        }

        public void SprInit()
        {
            sa = GetComponent<SkeletonAnimation>();
            md = GetComponent<MeshRenderer>();
            IsComm = md.material.name == "Comm (Instance)";
            isSpr = true;
            ResetBlinkTimer();
        }

        public void CharInit(Dictionary<string, Sprite> charSpriteList)
        {
            cs = GetComponent<CharState>();
            cs.Init(charSpriteList);
            isSpr = false;
        }

        public void Show()
        {
            if (isSpr)
            {
                if (mpb == null) mpb = new MaterialPropertyBlock();
                hiding = false;
                hideTimer = 0f;
                showTimer = 0f;
                showing = true;
                if (IsComm)
                {
                    if (md != null) md.material.SetColor(Color1, new Color(1, 1, 1, 0f));
                }
                else if (md != null)
                {
                    mpb.SetFloat(FillPhase, 1f);
                    md.SetPropertyBlock(mpb);
                }

                (sa != null ? sa.gameObject : gameObject).SetActive(true);
            }
            else
            {
                cs.Show();
            }
        }

        public void Hide()
        {
            if (isSpr)
            {
                if (mpb == null) mpb = new MaterialPropertyBlock();
                showing = false;
                showTimer = 0f;
                hideTimer = 0f;
                hiding = true;
            }
            else
            {
                cs.Hide();
            }
        }

        public void CancelTransitionState(bool setVisible)
        {
            if (isSpr)
            {
                showing = false;
                hiding = false;
                showTimer = 0f;
                hideTimer = 0f;

                if (setVisible && md != null)
                {
                    if (IsComm)
                    {
                        md.material.SetColor(Color1, new Color(1, 1, 1, 1f));
                    }
                    else
                    {
                        if (mpb == null) mpb = new MaterialPropertyBlock();
                        mpb.SetFloat(FillPhase, 0f);
                        md.SetPropertyBlock(mpb);
                    }
                }

                (sa != null ? sa.gameObject : gameObject).SetActive(setVisible);
            }
            else if (cs != null)
            {
                cs.CancelTransitionState(setVisible);
            }
            else
            {
                gameObject.SetActive(setVisible);
            }
        }

        public void HighLight(float f)
        {
            if (isSpr)
            {
                if (IsComm)
                {
                    md.material.SetColor(Color1, new Color(1, 1, 1, f));
                }
                else
                {
                    mpb = new MaterialPropertyBlock();
                    mpb.SetFloat(FillPhase, 1 - f);
                    md.SetPropertyBlock(mpb);
                }
            }
            else
            {
                cs.HighLight(f);
            }
        }

        public void SetSkin(string skinName)
        {
            if (!isSpr) return;
            sa.skeleton.SetSkin(skinName);
            sa.skeleton.SetSlotsToSetupPose();
        }

        public void SetState(string stateName)
        {
            if (isSpr)
            {
                if (stateName.EndsWith("01"))
                {
                    isEyeClose = false;
                    ResetBlinkTimer();
                    foreach (var a in sa.skeleton.Data.Animations.Where(a => a.Name.EndsWith("lose_" + stateName)))
                    {
                        eyeCloseName = a.Name;
                        isEyeClose = true;
                    }
                }
                else
                {
                    isEyeClose = false;
                    ResetBlinkTimer();
                }

                sa.AnimationState.SetAnimation(1, stateName, true);
            }
            else
            {
                cs.SetState(stateName);
            }
        }
    }
}
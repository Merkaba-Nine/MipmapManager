using System;
using System.Collections;
using System.Reflection;
using System.Text;
using BepInEx.Logging;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MipmapManager
{
    /// <summary>
    /// The performance overlay, built as a uGUI panel that copies its look from Tarkov's own
    /// notification toast (background sprite and colour, font, text colour, icon, padding).
    /// It slides down from the top of the screen when shown and back up when hidden.
    /// When fully hidden the canvas is disabled, so it costs nothing to render.
    /// </summary>
    internal sealed class ToastOverlay
    {
        private const float ShowSeconds = 0.35f;
        private const float HideSeconds = 0.25f;

        private readonly ManualLogSource _log;
        private GameObject _root;
        private Canvas _canvas;
        private RectTransform _slider;
        private CanvasGroup _group;
        private RectTransform _panel;
        private Image _background;
        private Image _icon;
        private LayoutElement _iconLayout;
        private TextMeshProUGUI _topText;
        private TextMeshProUGUI _bottomText;
        private RawImage _graph;
        private HorizontalLayoutGroup _panelLayout;

        private RectTransform _details;
        private RectTransform _detailsContent;
        private LayoutElement _detailsLayout;
        private CanvasGroup _detailsGroup;
        private float _expand = 1f;   // 0 = compact strip, 1 = full
        private const float DetailsSpacing = 5f;
        private RectMask2D _mask;
        private VerticalLayoutGroup _columnLayout;
        private Vector2 _detailsSize = new Vector2(FrameGraph.Width, FrameGraph.Height + 48f);
        private bool _wantCompact;
        private const float CompactSeconds = 0.3f;

        private float _anim;          // 0 = hidden, 1 = shown
        private bool _wantVisible;
        private float _x, _y, _scale = 1f;

        private Sprite _normalSprite;
        private Sprite _alertSprite;
        private bool _alert;

        public bool IsStyled { get; private set; }
        /// <summary>True while the plain fallback look is showing because Tarkov's toast wasn't loaded in time.</summary>
        public bool IsFallback { get; private set; }
        public string LastStyleIssue { get; private set; } = "not searched yet";
        public bool IsBuilt => _root != null;
        /// <summary>True while any part of the overlay is on screen (including animating).</summary>
        public bool IsOnScreen => _anim > 0f || _wantVisible;

        public ToastOverlay(ManualLogSource log)
        {
            _log = log;
        }

        public void Build(Texture graphTexture, Transform owner)
        {
            IsStyled = false;
            IsFallback = false;
            LastStyleIssue = "not searched yet";
            _root = new GameObject("MipmapManager_Overlay");
            // Stay inactive until a font is assigned: TextMeshPro errors out if it wakes up with no font.
            _root.SetActive(false);
            // Tarkov removes stray root objects while it boots, so live under the plugin's own object.
            if (owner != null) _root.transform.SetParent(owner, false);
            else UnityEngine.Object.DontDestroyOnLoad(_root);
            _root.hideFlags = HideFlags.DontSave;

            _canvas = _root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32000;
            _canvas.enabled = false;

            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            // No GraphicRaycaster: the overlay never blocks clicks.

            _slider = NewRect("Slider", _root.transform);
            _slider.anchorMin = _slider.anchorMax = new Vector2(0f, 1f);
            _slider.pivot = new Vector2(0f, 1f);
            _group = _slider.gameObject.AddComponent<CanvasGroup>();
            _group.interactable = false;
            _group.blocksRaycasts = false;

            _panel = NewRect("Toast", _slider);
            _panel.anchorMin = _panel.anchorMax = new Vector2(0f, 1f);
            _panel.pivot = new Vector2(0f, 1f);
            _background = _panel.gameObject.AddComponent<Image>();
            _background.raycastTarget = false;
            _background.color = new Color32(0, 0, 0, 200);

            _panelLayout = _panel.gameObject.AddComponent<HorizontalLayoutGroup>();
            _panelLayout.padding = new RectOffset(12, 14, 10, 10);
            _panelLayout.spacing = 10f;
            _panelLayout.childAlignment = TextAnchor.UpperLeft;
            _panelLayout.childControlWidth = true;
            _panelLayout.childControlHeight = true;
            _panelLayout.childForceExpandWidth = false;
            _panelLayout.childForceExpandHeight = false;
            var fitter = _panel.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var iconRect = NewRect("Icon", _panel);
            _icon = iconRect.gameObject.AddComponent<Image>();
            _icon.raycastTarget = false;
            _icon.preserveAspect = true;
            _iconLayout = iconRect.gameObject.AddComponent<LayoutElement>();
            SetIconSize(30f);

            var column = NewRect("Column", _panel);
            var colLayout = _columnLayout = column.gameObject.AddComponent<VerticalLayoutGroup>();
            colLayout.spacing = 5f;
            colLayout.childAlignment = TextAnchor.UpperLeft;
            colLayout.childControlWidth = true;
            colLayout.childControlHeight = true;
            colLayout.childForceExpandWidth = false;
            colLayout.childForceExpandHeight = false;
            _topText = NewText("Top", column);

            // Details (graph + VRAM lines) live in a clipped box whose size animates for compact mode.
            _details = NewRect("Details", column);
            _details.pivot = new Vector2(0f, 1f);
            _mask = _details.gameObject.AddComponent<RectMask2D>();
            _detailsGroup = _details.gameObject.AddComponent<CanvasGroup>();
            _detailsGroup.interactable = false;
            _detailsGroup.blocksRaycasts = false;
            _detailsLayout = _details.gameObject.AddComponent<LayoutElement>();

            _detailsContent = NewRect("Content", _details);
            _detailsContent.anchorMin = _detailsContent.anchorMax = new Vector2(0f, 1f);
            _detailsContent.pivot = new Vector2(0f, 1f);
            var contentLayout = _detailsContent.gameObject.AddComponent<VerticalLayoutGroup>();
            contentLayout.spacing = DetailsSpacing;
            contentLayout.childAlignment = TextAnchor.UpperLeft;
            contentLayout.childControlWidth = true;
            contentLayout.childControlHeight = true;
            contentLayout.childForceExpandWidth = false;
            contentLayout.childForceExpandHeight = false;
            _detailsContent.sizeDelta = _detailsSize;

            var graphRect = NewRect("Graph", _detailsContent);
            _graph = graphRect.gameObject.AddComponent<RawImage>();
            _graph.raycastTarget = false;
            _graph.texture = graphTexture;
            var graphLayout = graphRect.gameObject.AddComponent<LayoutElement>();
            graphLayout.preferredWidth = FrameGraph.Width;
            graphLayout.preferredHeight = FrameGraph.Height;
            graphLayout.minHeight = FrameGraph.Height;

            _bottomText = NewText("Bottom", _detailsContent);
            ApplyDetails();

            ApplyTransform();
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        private static TextMeshProUGUI NewText(string name, Transform parent)
        {
            var rect = NewRect(name, parent);
            var t = rect.gameObject.AddComponent<TextMeshProUGUI>();
            t.raycastTarget = false;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Overflow;
            t.alignment = TextAlignmentOptions.TopLeft;
            t.richText = true;
            t.fontSize = 16f;
            t.color = Color.white;
            return t;
        }

        private void SetIconSize(float size)
        {
            _iconLayout.preferredWidth = _iconLayout.minWidth = size;
            _iconLayout.preferredHeight = _iconLayout.minHeight = size;
        }

        #region Game style

        /// <summary>
        /// Looks for Tarkov's notification toast template and copies its look.
        /// Returns true once the game's style is applied, and stops searching after that.
        /// Also replaces the fallback look if Tarkov's UI loads late.
        /// </summary>
        public bool TryApplyGameStyle(string iconName, bool logLayout)
        {
            if (IsStyled && !IsFallback) return true;
            if (_root == null) return false;

            try
            {
                Type notifierType = GameTypes.Find("EFT.UI.NotifierView");
                if (notifierType == null)
                {
                    LastStyleIssue = "EFT.UI.NotifierView type not found";
                    return false;
                }

                UnityEngine.Object[] views = Resources.FindObjectsOfTypeAll(notifierType);
                if (views == null || views.Length == 0)
                {
                    LastStyleIssue = "notification UI not loaded yet";
                    return false;
                }

                Component template = null;
                FieldInfo templateField = notifierType.GetField("_defaultNotificationTemplate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (var v in views)
                {
                    template = templateField?.GetValue(v) as Component;
                    if (template != null) break;
                }
                if (template == null)
                {
                    LastStyleIssue = "toast template not loaded yet";
                    return false;
                }

                Type viewType = template.GetType();
                var bg = Get<Image>(viewType, template, "_background");
                var icon = Get<Image>(viewType, template, "_icon");
                var text = Get<TMP_Text>(viewType, template, "_text");
                Color? bgColor = GetColor(viewType, template, "_defaultBackgroundColor");
                Color? textColor = GetColor(viewType, template, "_defaultTextColor");

                if (text == null || text.font == null)
                {
                    LastStyleIssue = "toast template has no text or font";
                    return false;
                }

                if (logLayout) LogTemplate(template.transform, 0);

                // Background
                if (bg != null)
                {
                    _background.sprite = bg.sprite;
                    _background.type = bg.type;
                    _background.pixelsPerUnitMultiplier = bg.pixelsPerUnitMultiplier;
                    _background.fillCenter = bg.fillCenter;
                    if (bg.material != null && bg.material != bg.defaultMaterial) _background.material = bg.material;
                }
                _background.color = bgColor ?? new Color32(0, 0, 0, 200);

                // Text
                Color tc = textColor ?? text.color;
                if (tc.a <= 0.01f) tc = Color.white;
                foreach (var t in new[] { _topText, _bottomText })
                {
                    t.font = text.font;
                    t.fontSharedMaterial = text.fontSharedMaterial;
                    t.fontSize = text.fontSize > 1f ? text.fontSize : 16f;
                    t.fontStyle = text.fontStyle;
                    t.characterSpacing = text.characterSpacing;
                    t.lineSpacing = text.lineSpacing;
                    t.color = tc;
                }

                // Icon: chosen icon from the game's notification icon set, else the template's own.
                if (icon != null)
                {
                    _icon.color = icon.color.a > 0.01f ? icon.color : Color.white;
                    float size = icon.rectTransform.rect.width;
                    var le = icon.GetComponent<LayoutElement>();
                    if (le != null && le.preferredWidth > 0f) size = le.preferredWidth;
                    if (size < 8f) size = icon.rectTransform.sizeDelta.x;
                    if (size >= 8f && size <= 128f) SetIconSize(size);
                }
                _normalSprite = FindNotificationIcon(iconName) ?? icon?.sprite;
                _alertSprite = FindNotificationIcon("Alert") ?? _normalSprite;
                _icon.sprite = _alert ? _alertSprite : _normalSprite;
                _icon.enabled = _icon.sprite != null;

                // Padding and spacing from the toast's own layout groups.
                foreach (var lg in template.GetComponentsInChildren<HorizontalOrVerticalLayoutGroup>(true))
                {
                    if (lg.padding.left + lg.padding.right + lg.padding.top + lg.padding.bottom > 0)
                    {
                        // Keep at least a little breathing room so text never touches or crosses the edge.
                        _panelLayout.padding = new RectOffset(Mathf.Max(10, lg.padding.left), Mathf.Max(14, lg.padding.right),
                                                              Mathf.Max(8, lg.padding.top), Mathf.Max(8, lg.padding.bottom));
                        if (lg is HorizontalLayoutGroup && lg.spacing > 0f) _panelLayout.spacing = lg.spacing;
                        break;
                    }
                }

                IsStyled = true;
                IsFallback = false;
                _root.SetActive(true);
                _log.LogMessage("[MipmapManager] Overlay hooked successfully.");
                return true;
            }
            catch (Exception ex)
            {
                LastStyleIssue = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        /// <summary>Fallback when the toast template can't be found: use the game's Bender font if loaded.</summary>
        public bool ApplyFallbackStyle()
        {
            if (IsStyled || _root == null) return IsStyled;
            TMP_FontAsset font = null;
            foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (f == null) continue;
                if (font == null) font = f;
                if (f.name.IndexOf("bender", StringComparison.OrdinalIgnoreCase) >= 0) { font = f; break; }
            }
            if (font == null) return false;
            _topText.font = font;
            _bottomText.font = font;
            _icon.enabled = false;
            IsStyled = true;
            IsFallback = true;
            _root.SetActive(true);
            _log.LogMessage("[MipmapManager] Overlay hooked successfully (fallback style).");
            return true;
        }

        public void SetIcon(string iconName)
        {
            if (!IsStyled) return;
            Sprite s = FindNotificationIcon(iconName);
            if (s != null) _normalSprite = s;
            if (!_alert && _normalSprite != null) { _icon.sprite = _normalSprite; _icon.enabled = true; }
        }

        /// <summary>Swaps between the normal icon and Tarkov's red Alert icon. Does nothing if unchanged.</summary>
        public void SetAlert(bool alert)
        {
            if (alert == _alert) return;
            _alert = alert;
            if (!IsStyled || _icon == null) return;
            // The game's icons may not have been loaded when the overlay was styled, so look again.
            if (alert && (_alertSprite == null || _alertSprite == _normalSprite))
                _alertSprite = FindNotificationIcon("Alert") ?? _normalSprite;
            Sprite s = alert ? _alertSprite : _normalSprite;
            if (s != null) { _icon.sprite = s; _icon.enabled = true; }
        }

        private static Sprite FindNotificationIcon(string iconName)
        {
            try
            {
                Type hardType = GameTypes.Find("EFTHardSettings");
                Type enumType = GameTypes.Find("EFT.Communications.ENotificationIconType");
                if (hardType == null || enumType == null) return null;

                object hard = hardType.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
                if (hard == null) return null;
                object icons = hardType.GetField("StaticIcons")?.GetValue(hard);
                if (icons == null) return null;
                object dict = icons.GetType().GetField("NotificationSprites")?.GetValue(icons);
                if (!(dict is IDictionary map)) return null;

                object key = Enum.Parse(enumType, string.IsNullOrEmpty(iconName) ? "Default" : iconName, true);
                return map.Contains(key) ? map[key] as Sprite : null;
            }
            catch
            {
                return null;
            }
        }

        private static T Get<T>(Type t, object o, string field) where T : class
        {
            return t.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(o) as T;
        }

        private static Color? GetColor(Type t, object o, string field)
        {
            object v = t.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(o);
            return v is Color c ? c : (Color?)null;
        }

        private void LogTemplate(Transform tr, int depth)
        {
            if (depth > 6) return;
            var sb = new StringBuilder();
            sb.Append(' ', depth * 2).Append(tr.name).Append(" [");
            foreach (var c in tr.GetComponents<Component>())
            {
                if (c == null) continue;
                sb.Append(c.GetType().Name);
                if (c is Image img) sb.Append("(sprite=").Append(img.sprite != null ? img.sprite.name : "none").Append(", color=").Append(img.color).Append(", type=").Append(img.type).Append(')');
                if (c is TMP_Text tx) sb.Append("(font=").Append(tx.font != null ? tx.font.name : "none").Append(", size=").Append(tx.fontSize).Append(", color=").Append(tx.color).Append(')');
                if (c is HorizontalOrVerticalLayoutGroup lg) sb.Append("(pad=").Append(lg.padding).Append(", spacing=").Append(lg.spacing).Append(')');
                if (c is RectTransform rt) sb.Append("(size=").Append(rt.rect.size).Append(')');
                sb.Append(' ');
            }
            sb.Append(']');
            _log.LogInfo("[MipmapManager] Toast layout: " + sb);
            for (int i = 0; i < tr.childCount; i++) LogTemplate(tr.GetChild(i), depth + 1);
        }

        #endregion

        public void SetText(StringBuilder top, StringBuilder bottom)
        {
            if (_topText == null) return;
            _topText.text = top.ToString();
            string bottomText = bottom.ToString();
            _bottomText.text = bottomText;
            MeasureDetails(bottomText);
            ApplyDetails();
        }

        /// <summary>
        /// Works out the graph + VRAM lines size directly from the text, so the panel and its clip box
        /// always fit the longest line (no reliance on Unity's layout pass having run yet).
        /// </summary>
        private void MeasureDetails(string bottomText)
        {
            if (_bottomText == null || _bottomText.font == null) return;
            Vector2 text = _bottomText.GetPreferredValues(bottomText);
            float width = Mathf.Max(FrameGraph.Width, Mathf.Ceil(text.x) + 6f);
            float height = FrameGraph.Height + DetailsSpacing + Mathf.Ceil(text.y) + 10f; // room for descenders
            _detailsSize = new Vector2(width, height);
            _detailsContent.sizeDelta = _detailsSize;

            // Centre the FPS line on the icon, so the strip sits evenly and the full panel lines up too.
            if (_columnLayout != null && _iconLayout != null)
            {
                float line = _topText.GetPreferredValues(_topText.text).y;
                int pad = Mathf.Max(0, Mathf.RoundToInt((_iconLayout.preferredHeight - line) * 0.5f));
                if (_columnLayout.padding.top != pad) _columnLayout.padding = new RectOffset(0, 0, pad, 0);
            }
        }

        public void SetPlacement(float x, float y, float scale)
        {
            _x = x;
            _y = y;
            _scale = Mathf.Clamp(scale, 0.5f, 3f);
            ApplyTransform();
        }

        public void SetVisible(bool visible, bool instant = false)
        {
            if (visible && !_wantVisible && _panel != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_panel); // know the height before sliding in
            _wantVisible = visible;
            if (instant) _anim = visible ? 1f : 0f;
            if (_canvas != null && (visible || _anim > 0f) && IsStyled) _canvas.enabled = true;
            ApplyTransform();
        }

        /// <summary>Runs the slide animation. Call every frame; returns quickly when idle.</summary>
        public bool IsCompact => _wantCompact;

        /// <summary>Collapses to the single FPS strip, or expands back to the full panel, with a smooth resize.</summary>
        public void SetCompact(bool compact, bool instant = false)
        {
            _wantCompact = compact;
            if (instant) _expand = compact ? 0f : 1f;
            ApplyDetails();
        }

        private void ApplyDetails()
        {
            if (_details == null) return;
            float e = _expand * _expand * (3f - 2f * _expand); // smoothstep
            Vector2 size = _detailsSize;
            _detailsLayout.preferredHeight = _detailsLayout.minHeight = size.y * e;
            _detailsLayout.preferredWidth = _detailsLayout.minWidth = size.x * e;
            _detailsGroup.alpha = e;
            if (_mask != null) _mask.enabled = _expand > 0f && _expand < 1f; // clip only mid-animation
            if (_columnLayout != null) _columnLayout.spacing = 5f * e;
            bool on = _expand > 0f;
            if (_details.gameObject.activeSelf != on) _details.gameObject.SetActive(on);
        }

        public void Tick(float dt)
        {
            if (_root == null) return;
            if (!IsStyled)
            {
                _canvas.enabled = false;
                return;
            }

            float expandTarget = _wantCompact ? 0f : 1f;
            if (_expand != expandTarget)
            {
                _expand = Mathf.MoveTowards(_expand, expandTarget, dt / CompactSeconds);
                ApplyDetails();
            }

            float target = _wantVisible ? 1f : 0f;
            if (_anim == target)
            {
                if (!_wantVisible && _canvas.enabled) _canvas.enabled = false;
                return;
            }

            _canvas.enabled = true;
            float speed = _wantVisible ? 1f / ShowSeconds : 1f / HideSeconds;
            _anim = Mathf.MoveTowards(_anim, target, dt * speed);
            ApplyTransform();
            if (_anim <= 0f && !_wantVisible) _canvas.enabled = false;
        }

        private void ApplyTransform()
        {
            if (_slider == null) return;
            // Ease-out when dropping in, ease-in when sliding away.
            float e = _wantVisible ? 1f - Mathf.Pow(1f - _anim, 3f) : _anim * _anim * _anim;
            float height = _panel != null ? _panel.rect.height * _scale : 200f;
            float hiddenOffset = height + _y + 20f;
            _slider.localScale = new Vector3(_scale, _scale, 1f);
            _slider.anchoredPosition = new Vector2(_x, -_y + (1f - e) * hiddenOffset);
            _group.alpha = Mathf.Clamp01(e * 1.2f);
        }

        public void Destroy()
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
        }
    }
}

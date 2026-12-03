using System.Collections.Generic;
using ScavLib.gui.ugui;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ScavLib.gui.layout
{
    /// <summary>Routes the native hand's position and button state through Unity's standard control events.</summary>
    internal sealed class UiLayoutHand
    {
        private readonly GraphicRaycaster _raycaster;
        private readonly List<RaycastResult> _hits = new List<RaycastResult>();
        private PointerEventData _pointer;
        internal static UiLayoutHand Active { get; private set; }
        internal List<RaycastResult> Hits => _hits;
        internal Vector2 Position => _pointer?.position ?? Vector2.zero;

        internal UiLayoutHand(RectTransform screen)
        {
            var root = screen.gameObject;
            root.layer = LayerMask.NameToLayer("UI");
            root.AddComponent<Canvas>();
            _raycaster = root.AddComponent<GraphicRaycaster>();
            // Only the native hand dispatches pointer events inside this canvas.
            _raycaster.enabled = false;
            Active = this;
        }

        internal void Update(Vector2 position, bool pressed, bool held, bool released, Vector2 scrollDelta)
        {
            var events = EventSystem.current;
            if (!_raycaster || !events) return;
            if (_pointer == null)
                _pointer = new PointerEventData(events) { pointerId = -15, button = PointerEventData.InputButton.Left, position = position };
            var data = _pointer;
            data.delta = position - data.position;
            data.position = position;
            _hits.Clear();
            _raycaster.Raycast(data, _hits);
            data.pointerCurrentRaycast = _hits.Count > 0 ? _hits[0] : default;
            var target = data.pointerCurrentRaycast.gameObject;
            SetHover(target);

            if (pressed)
            {
                if (UguiOverlayLayer.OpenDropdown?.UsesHand == true)
                    UguiOverlayLayer.OpenDropdown.HandleOutsideClick(_hits, pressed: true);
                data.pressPosition = position;
                data.pointerPressRaycast = data.pointerCurrentRaycast;
                data.eligibleForClick = true;
                data.clickCount = 1;
                data.useDragThreshold = true;
                var selected = ExecuteEvents.GetEventHandler<ISelectHandler>(target);
                if (selected != events.currentSelectedGameObject) events.SetSelectedGameObject(null, data);
                data.pointerPress = ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerDownHandler) ??
                    ExecuteEvents.GetEventHandler<IPointerClickHandler>(target);
                data.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(target);
                ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.initializePotentialDrag);
            }
            if (held && data.pointerDrag)
            {
                float threshold = data.useDragThreshold ? events.pixelDragThreshold : 0;
                if (!data.dragging && (position - data.pressPosition).sqrMagnitude > threshold * threshold)
                {
                    ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.beginDragHandler);
                    data.dragging = true;
                    data.eligibleForClick = false;
                    if (data.pointerPress != data.pointerDrag)
                    {
                        ExecuteEvents.Execute(data.pointerPress, data, ExecuteEvents.pointerUpHandler);
                        data.pointerPress = null;
                    }
                }
                if (data.dragging) ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.dragHandler);
            }
            if (released) ReleasePress(target);
            if (target && scrollDelta != Vector2.zero)
            {
                data.scrollDelta = scrollDelta;
                ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.scrollHandler);
                data.scrollDelta = Vector2.zero;
            }
        }

        private void SetHover(GameObject target)
        {
            var current = ExecuteEvents.GetEventHandler<IPointerEnterHandler>(target);
            if (current == _pointer.pointerEnter) return;
            ExecuteEvents.Execute(_pointer.pointerEnter, _pointer, ExecuteEvents.pointerExitHandler);
            _pointer.pointerEnter = current;
            ExecuteEvents.Execute(current, _pointer, ExecuteEvents.pointerEnterHandler);
        }

        private void ReleasePress(GameObject target)
        {
            var data = _pointer;
            ExecuteEvents.Execute(data.pointerPress, data, ExecuteEvents.pointerUpHandler);
            if (data.eligibleForClick && data.pointerPress && data.pointerPress == ExecuteEvents.GetEventHandler<IPointerClickHandler>(target))
                ExecuteEvents.Execute(data.pointerPress, data, ExecuteEvents.pointerClickHandler);
            if (data.dragging) ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.endDragHandler);
            data.pointerPress = data.pointerDrag = null;
            data.dragging = data.eligibleForClick = false;
        }

        internal void Release()
        {
            if (_pointer != null)
            {
                ReleasePress(null);
                SetHover(null);
            }
            var events = EventSystem.current;
            if (events && events.currentSelectedGameObject && _raycaster &&
                events.currentSelectedGameObject.transform.IsChildOf(_raycaster.transform)) events.SetSelectedGameObject(null);
            if (Active == this) Active = null;
        }
    }

    /// <summary>Moves a layout slot through the normal Unity pointer dispatcher.</summary>
    internal sealed class UiLayoutDrag : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        private UiLayoutView _view;
        private string _target;
        private RectTransform _dragged, _parent;
        private Vector2 _pointerOrigin, _slotOrigin;

        internal void Bind(UiLayoutView view, string target)
        {
            _view = view;
            _target = target;
            if (!TryGetComponent<Graphic>(out _))
                gameObject.AddComponent<Image>().color = Color.clear;
        }

        public void OnBeginDrag(PointerEventData data)
        {
            _dragged = _target == "self" ? (RectTransform)transform : _view.Get<RectTransform>(_target);
            _parent = _dragged.parent as RectTransform;
            if (!_parent || !RectTransformUtility.ScreenPointToLocalPointInRectangle(_parent, data.pressPosition,
                data.pressEventCamera, out _pointerOrigin))
            {
                _dragged = null;
                return;
            }
            _slotOrigin = _dragged.anchoredPosition;
            if (_dragged.TryGetComponent<LayoutElement>(out var element)) element.ignoreLayout = true;
        }

        public void OnDrag(PointerEventData data)
        {
            if (_dragged && RectTransformUtility.ScreenPointToLocalPointInRectangle(_parent, data.position,
                data.pressEventCamera, out var position))
                _dragged.anchoredPosition = _slotOrigin + position - _pointerOrigin;
        }

        public void OnEndDrag(PointerEventData data) => _dragged = null;
    }
}

using Pulsar4X.Api;
using Pulsar4X.Client.Interface;
using Pulsar4X.Input;
using Pulsar4X.Orbital;
using SDL3;
using System;
using System.Diagnostics;
using System.Drawing;

namespace Pulsar4X.Client
{
    public class EntityLabel : IPointerHandler, IShape, IInteractable
    {
        public int EntityId { get; }
        public string SystemId { get; }
        internal UserOrbitSettings.OrbitBodyType BodyType { get; }
        public string Name => _name;
        /// <summary>What the tooltip says the entity is.</summary>
        internal string TypeName { get; }

        public byte Priority { get { return 120; } }

        protected readonly GlobalUIState _state;
        private readonly IPosition _position;
        private readonly double _radiusAU;
        // The least radius the leader keeps clear of, pixels: a jump point's flat icon.
        private readonly float _leastRadiusPx;

        protected virtual void DrawExt(IntPtr rendererPtr, Camera camera) {}
        protected virtual void OnFrameUpdateExt(Matrix matrix, Camera camera) {}

        private SDL.Color _color;
        protected string _name = "??";

        private IntPtr _nameTexture = IntPtr.Zero;
        protected SDL.FRect _nameRect = new ();

        public RectangleF Rect = new ();

        /// <summary>Set each frame by the map when the tilted view hides this label behind a nearer planet's disc
        /// (<see cref="Rendering.MapDistanceCull.HiddenBehindDisc"/>): it is not drawn and cannot be clicked.</summary>
        internal bool Occluded;

        /// <summary>The entity's position, metres, and where it was on screen at the last frame update (the leader's start).</summary>
        internal Orbital.Vector3 WorldPosition_m => _position.AbsolutePosition;
        internal Orbital.Vector2 AnchorScreen { get; private set; }

        // Start of the diagonal leader (just outside the body) and the elbow
        // where the 45° leader meets the horizontal underline beneath the label.
        private float _lineStartX;
        private float _lineStartY;
        private float _elbowX;
        private float _elbowY;

        // Minimum perpendicular offset (px) of the elbow from the body center,
        // extra gap added on top of the on-screen body radius so the leader
        // clears the body when zoomed in, and the small visible gap between
        // the body edge and the start of the leader.
        private const float MinLeaderOffset = 12f;
        private const float BodyEdgeGap = 18f;
        private const float BodyLineGap = 8f;

        private uint _padding = 0;
        public uint Padding {
            set {
                _padding = value;
                OnPaddingUpdate();
            }
            get {
                return _padding;
            }
        }

        private void OnPaddingUpdate()
        {
            Rect.Width = _nameRect.W + _padding * 2;
            Rect.Height = _nameRect.H + _padding * 2;
        }

        public EntityLabel(GlobalUIState state, EntitySnapshot entity, string systemId)
        {
            _state = state;
            EntityId = entity.Id;
            SystemId = systemId;
            BodyType = UserOrbitSettings.FromBodyKind(entity.Kind);
            // A doom body or debris cloud carries its chance of hitting (the snapshot, and so the label, is remade as it changes).
            _name = (entity.GetView<NameView>()?.Name ?? "Unknown") + DoomAsteroidDisplay.LabelSuffix(entity);
            if (entity.GetView<ContactView>() is { IsGhost: true } ghost)
            {
                _ghost = ghost;
                _ghostName = _name;
                TagGhost();
            }
            _position = new SnapshotPosition(state, systemId, entity.Id);
            var jumpPoint = entity.GetView<JumpPointView>();
            TypeName = jumpPoint == null ? BodyType.ToString() : jumpPoint.IsStabilized ? "Stabilized jump point" : "Unstabilized jump point";
            if (jumpPoint != null)
                _leastRadiusPx = 1.4f * (float)Rendering.JumpPointLook.IconMinPx;
            // A jump point has no size of its own: the label keeps clear of its drawn rift.
            _radiusAU = jumpPoint != null ? Distance.MToAU(Rendering.MapLod.JumpPointRadiusM * Rendering.JumpPointLook.Reach(jumpPoint.IsStabilized))
                : entity.GetView<MassVolumeView>() is { } massVolume ? Distance.MToAU(massVolume.RadiusMetres)
                : 0;

            _color = entity.Relation switch
            {
                OwnerRelation.Neutral => Styles.NeutralColor.ToSDLColor(),
                OwnerRelation.Owned or OwnerRelation.Friendly => Styles.Theme.Text.ToSDLColor(),
                _ => Styles.BadColor.ToSDLColor(),
            };
            if (_ghost != null)
                _color = new SDL.Color { R = (byte)(_color.R * 0.6), G = (byte)(_color.G * 0.6), B = (byte)(_color.B * 0.6), A = _color.A };

            MeasureName();
        }

        // A ghost's label says how long ago it was last seen, which goes on changing with no word from the server.
        private readonly ContactView? _ghost;
        private readonly string _ghostName = "";

        /// <summary>Puts the ghost's age after its name. True when the text changed.</summary>
        private bool TagGhost()
        {
            if (_ghost == null || _state.GameClient?.Galaxy.Time is not { } time)
                return false;
            string name = _ghostName + " · " + SensorContactPanel.GhostTag(_ghost, time.GameDateTime);
            if (name == _name)
                return false;
            _name = name;
            return true;
        }

        // Label font generation the cached name texture and size were made for.
        private int _labelFontGeneration;

        /// <summary>Measures the name with the current label font. Called on creation and whenever the UI scale changes the font size.</summary>
        private void MeasureName()
        {
            _labelFontGeneration = Styles.LabelFontGeneration;
            _nameRect.W = 0;
            _nameRect.H = 0;
            if (Styles.SDLLabelFont != IntPtr.Zero)
            {
                _nameRect.H = SDL3.TTF.GetFontHeight(Styles.SDLLabelFont);
                if (!string.IsNullOrEmpty(_name))
                {
                    SDL3.TTF.GetStringSize(Styles.SDLLabelFont, _name, 0, out int w, out _);
                    _nameRect.W = w;
                }
            }
            OnPaddingUpdate();
        }

        ~EntityLabel()
        {
            DestroyName();
        }

        private void DestroyName()
        {
            if (_nameTexture == IntPtr.Zero)
                return;

            var p = _nameTexture;
            _nameTexture = IntPtr.Zero;
            Pulsar4X.Client.Rendering.SdlTextureTracker.TrackDestroy(p);
            SDL.DestroyTexture(p);
        }

        private bool _hovered = false;
        public virtual bool OnPointerEnter(SDL.Event sevent)
        {
            _hovered = true;
            return true;
        }
        public virtual bool OnPointerExit(SDL.Event sevent)
        {
            /* If pointer moves moves out of a label and then comes back while
             * the button is still pressed, then OnPointerUp does still fire
             * even though _pressed is false. It's kinda difficult to do that,
             * unless you're doing it on purpose. It doesn't break anything,
             * but the label doesn't change to the correct color.
             */
            _pressed = false;

            _hovered = false;
            return true;
        }

        private bool _pressed = false;
        private bool _behindCamera = false;
        public virtual bool OnPointerDown(SDL.Event sevent)
        {
            _pressed = true;
            return true;
        }
        public virtual bool OnPointerUp(SDL.Event sevent)
        {
            _pressed = false;

            if (sevent.Button.Button == 1)
                _state.EntityClicked(EntityId, SystemId, MouseButtons.Primary);
            else if (sevent.Button.Button == 3)
                _state.EntityClicked(EntityId, SystemId, MouseButtons.Alt);
            return true;
        }

        public virtual bool Contains(System.Drawing.PointF point)
        {
            if (Occluded)
                return false;
            return Rect.Contains(point);
        }

        public void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            if (TagGhost() || _labelFontGeneration != Styles.LabelFontGeneration)
            {
                // The text or (with the UI scale) the label font size changed: drop the old text image and re-measure.
                DestroyName();
                MeasureName();
            }

            var worldPos = _position.AbsolutePosition;
            _behindCamera = _radiusAU > 0
                ? camera.IsBehindCamera(worldPos, Distance.AuToMt(_radiusAU))
                : camera.IsPointBehindCamera(worldPos);
            var (sphere, scale) = camera.SphereOnScreen(worldPos);
            var point = _radiusAU > 0 ? sphere : camera.ViewCoordinateV2_m(worldPos);
            AnchorScreen = point;

            float anchorX = (float)point.X;
            float anchorY = (float)point.Y;

            // Diagonal distance from body center to the elbow must clear the
            // body's on-screen radius. The leader rises by `offset` in both X
            // and Y, so its length along the diagonal is offset*sqrt(2).
            float viewRadius = MathF.Max(_leastRadiusPx, (float)(_radiusAU * camera.ZoomLevel * scale));
            const float invSqrt2 = 0.70710678f;
            float offset = MathF.Max(MinLeaderOffset, (viewRadius + BodyEdgeGap) * invSqrt2);

            // Start the leader a few pixels past the body edge so it doesn't touch.
            float startOffset = (viewRadius + BodyLineGap) * invSqrt2;
            _lineStartX = anchorX + startOffset;
            _lineStartY = anchorY + startOffset;

            // 45° leader down-right from the body, then horizontal under the label.
            _elbowX = anchorX + offset;
            _elbowY = anchorY + offset;

            _nameRect.X = (int)_elbowX;
            _nameRect.Y = (int)(_elbowY - _nameRect.H);

            Rect.Location = new (_nameRect.X - Padding, _nameRect.Y - Padding);

            OnFrameUpdateExt(matrix, camera);
        }

        private bool RenderName(IntPtr rendererPtr)
        {
            IntPtr textSurface = SDL3.TTF.RenderTextSolid(
                    Styles.SDLLabelFont,
                    _name,
                    0,
                    _color);
            Pulsar4X.Client.Rendering.SdlTextureTracker.TrackSurfaceCreate(textSurface, "EntityLabel");

            if (textSurface == IntPtr.Zero) {
                Trace.WriteLine("EntityLabel: failed to create surface");
                return false;
            }

            _nameTexture = SDL.CreateTextureFromSurface(rendererPtr, textSurface);
            Pulsar4X.Client.Rendering.SdlTextureTracker.TrackCreate(_nameTexture, "EntityLabel");

            if (_nameTexture == IntPtr.Zero) {
                Pulsar4X.Client.Rendering.SdlTextureTracker.TrackSurfaceDestroy(textSurface);
                SDL.DestroySurface(textSurface);

                Trace.WriteLine("EntityLabel: failed to create texture from surface");
                return false;
            }

            Pulsar4X.Client.Rendering.SdlTextureTracker.TrackSurfaceDestroy(textSurface);
            SDL.DestroySurface(textSurface);

            return true;
        }

        public void Draw(IntPtr rendererPtr, Camera camera)
        {
            if (_behindCamera || Occluded || rendererPtr == IntPtr.Zero ||
                    ! camera.IsOnScreen(Rect.X, Rect.Y, Rect.Width, Rect.Height))
                return;

            if (_pressed || _hovered)
            {
                byte r, g, b, a;
                SDL.GetRenderDrawColor(rendererPtr, out r, out g, out b, out a);

                if (_pressed)
                {
                    var c = Styles.Theme.ButtonActive;
                    SDL.SetRenderDrawColor(rendererPtr, c.R, c.G, c.B, c.A);
                }
                else if (_hovered)
                {
                    var c = Styles.Theme.ButtonHovered;
                    SDL.SetRenderDrawColor(rendererPtr, c.R, c.G, c.B, c.A);
                }

                SDL.FRect frect = new () {
                    X = Rect.X,
                    Y = Rect.Y,
                    W = Rect.Width,
                    H = Rect.Height
                };

                SDL.RenderFillRect(rendererPtr, frect);

                SDL.SetRenderDrawColor(rendererPtr, r, g, b ,a);
            }

            if (_nameTexture == IntPtr.Zero && ! RenderName(rendererPtr))
                return; // failure

            // Leader line: diagonal from body at 45° down-right, then horizontal under the label.
            byte lr, lg, lb, la;
            SDL.GetRenderDrawColor(rendererPtr, out lr, out lg, out lb, out la);
            SDL.SetRenderDrawColor(rendererPtr, _color.R, _color.G, _color.B, _color.A);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, _lineStartX, _lineStartY, _elbowX, _elbowY);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, _elbowX, _elbowY, _elbowX + _nameRect.W, _elbowY);
            SDL.SetRenderDrawColor(rendererPtr, lr, lg, lb, la);

            SDL.RenderTexture(rendererPtr, _nameTexture, IntPtr.Zero, in _nameRect);

            DrawExt(rendererPtr, camera);
        }

        protected bool IsHovered => _hovered;
    }
}

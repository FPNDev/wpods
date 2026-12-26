import { createBatteries } from '../components/batteryRing';
import { createListeningModes } from '../components/listeningModes';
import { setAttr, setClass, setHidden, setText } from '../dom';
import { t } from '../i18n';
import { Art, Icon, Spinner } from '../icons';
import type { ListeningMode, Offer } from '../protocol';

type OfferView = {
  el: HTMLDivElement;
  connect: HTMLButtonElement;
  focusMode: () => HTMLInputElement | null;
  render: (offer: Offer) => void;
};

export const createOfferView = (o: {
  onConnect: () => void;
  onSecondary: () => void;
  onDisconnect: () => void;
  onVolume: (value: number) => void;
  onMode: (mode: ListeningMode) => void;
}): OfferView => {
  let name!: HTMLParagraphElement;
  let sub!: HTMLParagraphElement;
  let disconnect!: HTMLButtonElement;
  let volume!: HTMLDivElement;
  let slider!: HTMLInputElement;
  let percent!: HTMLSpanElement;
  let dragging = false;
  let currentId: string | null = null;
  const showLevel = (value?: number): void => {
    slider.style.setProperty('--v', (value ?? 0) + '%');
    setText(percent, value === undefined ? '—%' : t('battery.pct', { pct: value }));
  };
  let connect!: HTMLButtonElement;
  let connectLabel!: HTMLSpanElement;
  let secondary!: HTMLButtonElement;
  let actions!: HTMLDivElement;
  const modes = createListeningModes('popupMode', o.onMode);
  let art = Art({ model: 'pro', class: 'wp-popup__art' });
  let artModel = 'pro';
  const batteries = createBatteries(true);
  const el = (
    <div class="wp-popup__view">
      {art}
      <div class="wp-popup__id">
        <p class="wp-popup__name" ref={name} />
        <p class="wp-popup__sub" ref={sub} />
        <button
          type="button"
          class="wp-popup__connected"
          ref={disconnect}
          l:aria-label="home.disconnect"
          onclick={o.onDisconnect}
          hidden
        >
          <Icon name="power" />
          <span l:text="status.connected" />
        </button>
      </div>
      {batteries.el}
      <div class="wp-slider wp-popup__volume" hidden ref={volume}>
        <Icon name="speaker" class="wp-slider__icon" />
        <input
          type="range"
          class="wp-slider__input"
          min="0"
          max="100"
          step="1"
          l:aria-label="popup.systemVolume"
          ref={slider}
          onpointerdown={() => {
            dragging = true;
          }}
          onpointerup={() => {
            dragging = false;
          }}
          onpointercancel={() => {
            dragging = false;
          }}
          onblur={() => {
            dragging = false;
          }}
          oninput={() => {
            const level = Number(slider.value);
            showLevel(level);
            o.onVolume(level);
          }}
        />
        <span class="wp-slider__value" ref={percent} />
      </div>
      {modes.el}
      <div class="wp-popup__actions" ref={actions}>
        <button
          type="button"
          class="wp-btn wp-btn--primary wp-btn--lg wp-btn--block"
          ref={connect}
          onclick={o.onConnect}
        >
          <Spinner class="wp-spinner--sm" />
          <span ref={connectLabel} />
        </button>
        <button
          type="button"
          class="wp-btn wp-btn--subtle wp-btn--block"
          ref={secondary}
          onclick={o.onSecondary}
        />
      </div>
    </div>
  ) as HTMLDivElement;

  return {
    el,
    connect,
    focusMode: modes.focusTarget,
    render: (offer) => {
      if (offer.art !== artModel) {
        artModel = offer.art;
        const next = Art({ model: offer.art, class: 'wp-popup__art' });
        art.replaceWith(next);
        art = next;
      }
      setAttr(art, 'aria-label', t(`art.${offer.art}`));
      const busy = offer.state === 'connecting';
      const card =
        offer.state === 'connected' ||
        offer.state === 'battery' ||
        offer.state === 'trayConnected';
      const offline = offer.state === 'trayDisconnected';
      const tray = offer.state === 'trayConnected';
      if (!card || currentId !== offer.id) {
        dragging = false;
      }
      currentId = offer.id;
      setText(name, offer.name);
      setClass(art, 'wp-popup__art--compact', card);
      setHidden(disconnect, !tray);
      setAttr(disconnect, 'title', t('home.disconnect'));
      setHidden(sub, tray || (!card && !offline));
      if (!tray && (card || offline)) {
        const status = offline
          ? 'status.notConnected'
          : offer.state === 'battery'
            ? 'popup.caseOpen'
            : 'popup.connected';
        setText(sub, t(status));
      }
      setHidden(volume, !card);
      setHidden(modes.el, !card);
      if (card) {
        if (!dragging) {
          slider.disabled = offer.volume === undefined;
          slider.value = String(offer.volume ?? 0);
          showLevel(offer.volume);
        }
        modes.set(offer.listeningMode ?? null);
        for (const mode of ['off', 'transparency', 'adaptive', 'noiseCancellation'] as const) {
          modes.lockItem(mode, !offer.enabledModes?.includes(mode), null);
        }
      }
      setHidden(batteries.el, offline);
      batteries.update(
        offer.batteries,
        { left: '', right: '' },
        offer.art === 'pro' ? 'case-pro' : 'case',
      );
      setHidden(actions, card || offline);
      setClass(connect, 'is-loading', busy);
      setAttr(connect, 'aria-disabled', busy ? 'true' : null);
      setText(connectLabel, t(busy ? 'popup.connecting' : 'popup.connect'));
      setText(secondary, t(busy ? 'popup.cancel' : 'popup.notNow'));
    },
  };
};

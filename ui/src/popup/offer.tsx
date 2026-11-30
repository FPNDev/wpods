import { createBatteries } from '../components/batteryRing';
import { setAttr, setClass, setHidden, setText } from '../dom';
import { t } from '../i18n';
import { Art, Spinner } from '../icons';
import type { Offer } from '../protocol';

type OfferView = {
  el: HTMLDivElement;
  connect: HTMLButtonElement;
  openMain: HTMLButtonElement;
  render: (offer: Offer) => void;
};

export const createOfferView = (o: {
  onConnect: () => void;
  onSecondary: () => void;
  onOpenMain: () => void;
}): OfferView => {
  let name!: HTMLParagraphElement;
  let sub!: HTMLParagraphElement;
  let connect!: HTMLButtonElement;
  let connectLabel!: HTMLSpanElement;
  let secondary!: HTMLButtonElement;
  let openMain!: HTMLButtonElement;
  let art = Art({ model: 'pro', class: 'wp-popup__art' });
  let artModel = 'pro';
  const batteries = createBatteries(true);
  const el = (
    <div class="wp-popup__view">
      {art}
      <div class="wp-popup__id">
        <p class="wp-popup__name" ref={name} />
        <p class="wp-popup__sub" ref={sub} />
      </div>
      {batteries.el}
      <div class="wp-popup__actions">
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
        <button
          type="button"
          class="wp-btn wp-btn--subtle wp-btn--block"
          aria-keyshortcuts="Control+O"
          l:text="popup.openMain"
          ref={openMain}
          onclick={o.onOpenMain}
        />
      </div>
    </div>
  ) as HTMLDivElement;

  return {
    el,
    connect,
    openMain,
    render: (offer) => {
      if (offer.art !== artModel) {
        artModel = offer.art;
        const next = Art({ model: offer.art, class: 'wp-popup__art' });
        art.replaceWith(next);
        art = next;
      }
      setAttr(art, 'aria-label', t(`art.${offer.art}`));
      const busy = offer.state === 'connecting';
      const card = offer.state === 'connected' || offer.state === 'battery';
      setText(name, offer.name);
      setText(
        sub,
        t(
          offer.state === 'connected'
            ? 'popup.connected'
            : offer.state === 'battery'
              ? 'popup.caseOpen'
              : 'status.elsewhere',
        ),
      );
      batteries.update(
        offer.batteries,
        { left: '', right: '' },
        offer.art === 'pro' ? 'case-pro' : 'case',
      );
      setHidden(connect, card);
      setHidden(secondary, card);
      setHidden(openMain, !card);
      setAttr(openMain, 'title', t('popup.openMainHint'));
      setClass(connect, 'is-loading', busy);
      setAttr(connect, 'aria-disabled', busy ? 'true' : null);
      setText(connectLabel, t(busy ? 'popup.connecting' : 'popup.connect'));
      setText(secondary, t(busy ? 'popup.cancel' : 'popup.notNow'));
    },
  };
};

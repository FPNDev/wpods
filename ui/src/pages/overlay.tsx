/* Heart rate overlay page: switch it on, place it (presets, or unlock and drag it on screen) and style it. Every
   control sends only the field it changed; the host saves it, applies it to the overlay and echoes the config. */
import { Note } from '../components/common';
import { createSegmented } from '../components/segmented';
import { createSwitchRow } from '../components/switchRow';
import { setChecked, setHidden, setText } from '../dom';
import { post } from '../host';
import { type LabelKey } from '../i18n';
import type {
  HeartOverlay,
  OverlayColorMode,
  OverlayPreset,
  OverlayStyle,
} from '../protocol';
import { capsOf, store } from '../state';
import type { Ctx, Page } from './page';

const PRESETS: { value: OverlayPreset; label: LabelKey }[] = [
  { value: 'topLeft', label: 'overlay.topLeft' },
  { value: 'topCenter', label: 'overlay.topCenter' },
  { value: 'topRight', label: 'overlay.topRight' },
  { value: 'bottomLeft', label: 'overlay.bottomLeft' },
  { value: 'bottomCenter', label: 'overlay.bottomCenter' },
  { value: 'bottomRight', label: 'overlay.bottomRight' },
];
// While dragging a slider the overlay follows at most this often; the release always sends the final value.
const LIVE_MS = 150;

type Slider = {
  row: HTMLDivElement;
  input: HTMLInputElement;
  value: HTMLSpanElement;
};

export const createOverlay = (ctx: Ctx): Page => {
  const set = (patch: Partial<HeartOverlay>): void => {
    Object.assign(store.heartOverlay, patch);
    post({ type: 'setHeartOverlay', value: patch });
    ctx.update('overlay');
  };
  const toggle = (
    id: string,
    title: LabelKey,
    desc: LabelKey | null,
    key: 'enabled' | 'showUnit' | 'pulse' | 'background' | 'hideWhenNoReading' | 'autoStart',
  ) =>
    createSwitchRow({
      id,
      title,
      desc,
      onChange: (value) => {
        set({ [key]: value });
      },
    });
  const slider = (
    id: string,
    title: LabelKey,
    min: number,
    max: number,
    key: 'scale' | 'opacity',
  ): Slider => {
    let input!: HTMLInputElement;
    let value!: HTMLSpanElement;
    let last = 0;
    const row = (
      <div class="wp-row wp-row--stack">
        <div class="wp-row__head">
          <div class="wp-row__text">
            <span class="wp-row__title" id={id} l:text={title} />
          </div>
        </div>
        <div class="wp-slider">
          <input
            class="wp-slider__input"
            type="range"
            min={String(min)}
            max={String(max)}
            step="5"
            aria-labelledby={id}
            ref={input}
            oninput={() => {
              const v = Number(input.value);
              setText(value, `${v}%`);
              const now = performance.now();
              if (now - last >= LIVE_MS) {
                last = now;
                set({ [key]: v });
              }
            }}
            onchange={() => {
              set({ [key]: Number(input.value) });
            }}
          />
          <span class="wp-slider__value" ref={value} />
        </div>
      </div>
    ) as HTMLDivElement;

    return { row, input, value };
  };

  const enabled = toggle(
    'overlayEnabledTitle',
    'overlay.enabled',
    'overlay.enabledDesc',
    'enabled',
  );
  const edit = createSwitchRow({
    id: 'overlayEditTitle',
    title: 'overlay.edit',
    desc: 'overlay.editDesc',
    onChange: (value) => {
      set({ locked: !value });
    },
  });
  const style = createSegmented<OverlayStyle>({
    name: 'overlayStyle',
    legend: 'overlay.style',
    items: [
      { value: 'heartBpm', label: 'overlay.styleHeart' },
      { value: 'bpm', label: 'overlay.styleNumber' },
      { value: 'graph', label: 'overlay.styleGraph' },
    ],
    onChange: (value) => {
      set({ style: value });
    },
  });
  const colorMode = createSegmented<OverlayColorMode>({
    name: 'overlayColorMode',
    legend: 'overlay.colorMode',
    items: [
      { value: 'fixed', label: 'overlay.colorFixed' },
      { value: 'zones', label: 'overlay.colorZones' },
    ],
    onChange: (value) => {
      set({ colorMode: value });
    },
  });
  const size = slider('overlaySizeTitle', 'overlay.size', 50, 300, 'scale');
  const opacity = slider(
    'overlayOpacityTitle',
    'overlay.opacity',
    20,
    100,
    'opacity',
  );
  const showUnit = toggle(
    'overlayUnitTitle',
    'overlay.showUnit',
    null,
    'showUnit',
  );
  const pulse = toggle(
    'overlayPulseTitle',
    'overlay.pulse',
    'overlay.pulseDesc',
    'pulse',
  );
  const background = toggle(
    'overlayBackgroundTitle',
    'overlay.background',
    null,
    'background',
  );
  const hideNoReading = toggle(
    'overlayHideTitle',
    'overlay.hideNoReading',
    'overlay.hideNoReadingDesc',
    'hideWhenNoReading',
  );
  const autoStart = toggle(
    'overlayAutoTitle',
    'overlay.autoStart',
    'overlay.autoStartDesc',
    'autoStart',
  );
  let colorInput!: HTMLInputElement;
  let colorRow!: HTMLDivElement;
  const noSensor = Note({ label: 'overlay.noSensor', warning: true });

  const el = (
    <div class="wp-page">
      {Note({ label: 'overlay.note' })}
      {noSensor}
      <section class="wp-group">
        <div class="wp-list">
          {enabled.row}
          {edit.row}
        </div>
      </section>
      <section class="wp-group">
        <h2 class="wp-group__title" l:text="overlay.position" />
        <div class="wp-list">
          <div class="wp-row wp-row--stack">
            <div class="wp-overlay__presets">
              {PRESETS.map((preset) => (
                <button
                  type="button"
                  class="wp-btn wp-btn--secondary"
                  l:text={preset.label}
                  onclick={() => {
                    post({ type: 'placeHeartOverlay', name: preset.value });
                  }}
                />
              ))}
            </div>
          </div>
        </div>
      </section>
      <section class="wp-group">
        <h2 class="wp-group__title" l:text="overlay.look" />
        <div class="wp-list">
          <div class="wp-row wp-row--stack">
            <div class="wp-row__head">
              <div class="wp-row__text">
                <span class="wp-row__title" l:text="overlay.style" />
              </div>
            </div>
            {style.el}
          </div>
          <div class="wp-row wp-row--stack">
            <div class="wp-row__head">
              <div class="wp-row__text">
                <span class="wp-row__title" l:text="overlay.colorMode" />
              </div>
            </div>
            {colorMode.el}
          </div>
          <div class="wp-row" ref={colorRow}>
            <div class="wp-row__text">
              <span class="wp-row__title" id="overlayColorTitle" l:text="overlay.color" />
            </div>
            <input
              class="wp-overlay__color"
              type="color"
              aria-labelledby="overlayColorTitle"
              ref={colorInput}
              onchange={() => {
                set({ color: colorInput.value.toUpperCase() });
              }}
            />
          </div>
          {size.row}
          {opacity.row}
          {showUnit.row}
          {pulse.row}
          {background.row}
        </div>
      </section>
      <section class="wp-group">
        <h2 class="wp-group__title" l:text="overlay.behavior" />
        <div class="wp-list">
          {hideNoReading.row}
          {autoStart.row}
        </div>
      </section>
    </div>
  ) as HTMLDivElement;

  const render = (): void => {
    const o = store.heartOverlay;
    setChecked(enabled.input, o.enabled);
    setChecked(edit.input, !o.locked);
    style.set(o.style);
    colorMode.set(o.colorMode);
    // Zone colours replace the fixed colour.
    setHidden(colorRow, o.colorMode === 'zones');
    if (colorInput.value.toUpperCase() !== o.color.toUpperCase()) {
      colorInput.value = o.color.toLowerCase();
    }
    size.input.value = String(o.scale);
    setText(size.value, `${o.scale}%`);
    opacity.input.value = String(o.opacity);
    setText(opacity.value, `${o.opacity}%`);
    setChecked(showUnit.input, o.showUnit);
    setChecked(pulse.input, o.pulse);
    setChecked(background.input, o.background);
    setChecked(hideNoReading.input, o.hideWhenNoReading);
    setChecked(autoStart.input, o.autoStart);
    setHidden(
      noSensor,
      store.devices.some((d) => capsOf(d).has('heartRate')),
    );
  };

  return { el, sections: { overlay: render, page: render } };
};

import type { ListeningMode } from '../protocol';
import { createSegmented } from './segmented';

export const createListeningModes = (
  name: string,
  onChange: (mode: ListeningMode) => void,
) =>
  createSegmented<ListeningMode>({
    name,
    legend: 'nc.title',
    icons: true,
    items: [
      { value: 'off', label: 'nc.off', icon: 'nc-off' },
      {
        value: 'transparency',
        label: 'nc.transparency',
        icon: 'nc-transparency',
      },
      { value: 'adaptive', label: 'nc.adaptive', icon: 'nc-adaptive' },
      {
        value: 'noiseCancellation',
        label: 'nc.noiseCancellation',
        icon: 'nc-anc',
      },
    ],
    onChange,
  });

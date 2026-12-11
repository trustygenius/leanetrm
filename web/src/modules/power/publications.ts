import type { WebPublicationModule } from '../../product-modules.js';
import type { PriceAuthoringOptions } from '../../price-authoring-ui.js';
import { setupPowerPublicationPreview } from '../../power-publication-preview.js';

// D570 Stage 1 Power price-publication preview module.
export const powerPublicationModule: WebPublicationModule = {
  id: 'power',
  hostId: 'price-publications-power',
  mount(host, options, selected, indexName) {
    const captured = setupPowerPublicationPreview(
      host,
      options as PriceAuthoringOptions,
      selected as Parameters<typeof setupPowerPublicationPreview>[2],
      indexName,
    );
    return {
      sync: captured.sync,
      reset: captured.reset,
      hidesOccurrencePreview: implementation => implementation === 'power_captured_hourly_v1',
      implementationNote: implementation =>
        implementation === 'power_captured_hourly_v1'
          ? 'Uses captured hourly LMPs and corrections under the curve’s saved policy. Captured prices carry no official final-release assertion. Inspect the hourly capture below.'
          : null,
    };
  },
};

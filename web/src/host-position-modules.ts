import { PositionModuleRegistry } from './product-modules.js';
import type { DetailRead } from './position-panel.js';
import { powerPositionModule } from './modules/power/positions.js';

// D570 Host composition root for Blotter & position-window detail readers.
export const hostPositionModules = new PositionModuleRegistry<DetailRead>([powerPositionModule]);

import { ProductModuleRegistry } from './product-modules.js';
import { powerWebModule } from './modules/power/manifest.js';

// D570 Host composition root for pure web product-module metadata (safe for every bundle entry point).
export const hostProductModules = new ProductModuleRegistry([powerWebModule]);

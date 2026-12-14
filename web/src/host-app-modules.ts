import { AppModuleHost, type AppModuleServices } from './product-modules.js';
import { powerAppModule } from './modules/power/index.js';

// D570 Host composition root for main-window product views and tickets.
export function createHostAppModules(services: AppModuleServices): AppModuleHost {
  return new AppModuleHost([powerAppModule], services);
}

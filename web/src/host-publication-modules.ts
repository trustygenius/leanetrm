import { PublicationModuleRegistry } from './product-modules.js';
import { powerPublicationModule } from './modules/power/publications.js';

// D570 Host composition root for price-publication preview extensions.
export const hostPublicationModules = new PublicationModuleRegistry([powerPublicationModule]);

'use client';

import { storedFlag } from './storedFlag';

const hideBots = storedFlag('tumo-issues.hideBots');

/** The remembered "Hide bots" choice. */
export const useStoredHideBots = hideBots.useStored;

export const storeHideBots = hideBots.store;

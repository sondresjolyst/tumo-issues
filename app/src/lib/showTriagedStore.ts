'use client';

import { storedFlag } from './storedFlag';

const showTriaged = storedFlag('tumo-issues.showTriaged');

/** The remembered "Show triaged" choice of the inbox. */
export const useStoredShowTriaged = showTriaged.useStored;

export const storeShowTriaged = showTriaged.store;

import { createContext } from 'react';
import type { SettingsFocus } from './settingsSections';

/** The setting a search opened Settings for; its row marks itself. */
export const FocusContext = createContext<SettingsFocus | null>(null);

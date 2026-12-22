/** The saved settings and how a page changes them. Each change is saved to the server (see useSettingSaver). */
export interface SettingsValues {
    settings: Record<string, string>;
    handleToggle: (key: string, currentValue: string) => void;
    /** `typed` values are saved once typing pauses. */
    handleValueChange: (key: string, newValue: string, typed?: boolean) => void;
}

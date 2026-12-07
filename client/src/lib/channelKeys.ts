import type { ChannelKey, ChannelKeyType } from '../types';

/** What the editor needs to know about each key type. `digits` is the hex length of the key. */
export const KEY_TYPES: Record<ChannelKeyType, { label: string; digits: number }> = {
    adp: { label: 'ADP (RC4)', digits: 10 },
    des: { label: 'DES-OFB', digits: 16 },
    aes128: { label: 'AES-128', digits: 32 },
    aes256: { label: 'AES-256', digits: 64 },
    basic: { label: 'Basic Privacy', digits: 0 },
    rc4: { label: 'Enhanced Privacy (RC4)', digits: 10 },
};

/** The key types a mode can use; empty for analog modes. */
export const keyTypesForMode = (mode: string): ChannelKeyType[] =>
    mode === 'P25' ? ['adp', 'des', 'aes128', 'aes256']
        : mode === 'DMR' ? ['basic', 'rc4', 'aes128', 'aes256']
            : [];

/** The entries of a key list that apply to a mode. */
export const keysForMode = (keys: ChannelKey[] | null | undefined, mode: string): ChannelKey[] => {
    const types = keyTypesForMode(mode);
    return (keys ?? []).filter(k => types.includes(k.type));
};

/** A problem between entries, or null. Each field checks its own format. */
export const keyListError = (keys: ChannelKey[]): string | null => {
    if (keys.length > 1 && keys.some(k => k.type === 'basic')) return "A Basic Privacy key must be the channel's only key.";
    const ids = keys.map(k => k.keyId).filter(id => id != null);
    const repeated = ids.find((id, i) => ids.indexOf(id) !== i);
    return repeated != null ? `Key ID ${repeated.toString(16).toUpperCase()} is used twice.` : null;
};

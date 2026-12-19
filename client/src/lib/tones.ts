/** The range the receiver can require, in Hz. */
export const CTCSS_MIN = 60;
export const CTCSS_MAX = 260;

/**
 * The CTCSS frequency in a typed tone, such as "136.5", "136.5 Hz" or "PL 136.5", or null for
 * anything else: a DCS code, a NAC, or a number out of range.
 */
export const parseCtcss = (text: string | null | undefined): number | null => {
    const m = /^(?:(?:PL|TPL|CTCSS)\s*)?(\d{2,3}(?:\.\d)?)\s*(?:Hz|PL|CTCSS)?$/i.exec(text?.trim() ?? '');
    const hz = m ? Number(m[1]) : NaN;
    return hz >= CTCSS_MIN && hz <= CTCSS_MAX ? hz : null;
};

export const isFm = (mode: string) => mode === 'NFM' || mode === 'FM';

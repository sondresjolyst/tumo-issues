/** Background and text colors for a GitHub label, with dark text on light colors and white on dark ones. */
export function labelStyle(color: string): { backgroundColor: string; color: string } {
    const hex = /^[0-9a-f]{6}$/i.test(color) ? color : 'e5e7eb';
    const [r, g, b] = [0, 2, 4].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255);
    const lin = (c: number) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
    const luminance = 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
    // The contrast against white and against gray 900 decides the text color.
    const onWhite = 1.05 / (luminance + 0.05);
    const onDark = (luminance + 0.05) / 0.0592;
    return { backgroundColor: `#${hex}`, color: onDark >= onWhite ? '#111827' : '#ffffff' };
}

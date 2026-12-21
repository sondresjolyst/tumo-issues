/** The selection with `ids` checked or unchecked. */
export function toggleIds(current: ReadonlySet<number>, ids: number[], checked: boolean): Set<number> {
    const next = new Set(current);
    for (const id of ids) {
        if (checked) next.add(id);
        else next.delete(id);
    }
    return next;
}

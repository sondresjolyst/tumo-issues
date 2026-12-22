/**
 * The right side of a page heading: the page's summary line, and below it a line kept free for the reconnecting note,
 * so the layout stays put when the note comes and goes.
 */
export function HeadingAside({ reconnecting, children }: { reconnecting: boolean; children?: React.ReactNode }) {
    return (
        <div className="flex flex-col items-end text-sm text-gray-600">
            <div className="min-h-5">{children}</div>
            <p role="status" className="h-5 text-amber-700">
                {reconnecting ? 'Reconnecting to the server...' : ''}
            </p>
        </div>
    );
}

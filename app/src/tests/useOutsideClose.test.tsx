import { useRef, useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useOutsideClose } from '@/lib/useOutsideClose';

const close = vi.fn();

function Page({ active = true }: { active?: boolean }) {
    const panelRef = useRef<HTMLElement>(null);
    const [menu, setMenu] = useState(false);
    const [reply, setReply] = useState('');
    useOutsideClose(active, panelRef, close);
    return (
        <>
            <main>
                <p>Empty board space</p>
                <button type="button">Other card</button>
                <button type="button" aria-expanded={menu} aria-controls={menu ? 'menu' : undefined} onClick={() => setMenu(!menu)}>
                    Repos
                </button>
                {menu && (
                    <div id="menu" role="group" aria-label="Repos menu">
                        <p>Menu padding</p>
                    </div>
                )}
                <section ref={panelRef} aria-label="Panel">
                    <p>Panel text</p>
                    <textarea aria-label="Reply" data-reply-box="" value={reply} onChange={(e) => setReply(e.target.value)} />
                    <textarea aria-label="Note" />
                </section>
            </main>
            <div>Toast outside main</div>
        </>
    );
}

beforeEach(() => close.mockReset());

describe('useOutsideClose', () => {
    it('a click on empty space outside the panel closes it', async () => {
        const user = userEvent.setup();
        render(<Page />);
        await user.click(screen.getByText('Empty board space'));
        expect(close).toHaveBeenCalledTimes(1);
    });

    it('a click inside the panel keeps it open', async () => {
        const user = userEvent.setup();
        render(<Page />);
        await user.click(screen.getByText('Panel text'));
        expect(close).not.toHaveBeenCalled();
    });

    it('a click on a control such as another card keeps the panel open, the control does its own job', async () => {
        const user = userEvent.setup();
        render(<Page />);
        await user.click(screen.getByRole('button', { name: 'Other card' }));
        expect(close).not.toHaveBeenCalled();
    });

    it('a drag from empty space keeps the panel open', async () => {
        const user = userEvent.setup();
        render(<Page />);
        const space = screen.getByText('Empty board space');
        await user.pointer([
            { keys: '[MouseLeft>]', target: space, coords: { clientX: 10, clientY: 10 } },
            { target: space, coords: { clientX: 80, clientY: 12 } },
            { keys: '[/MouseLeft]', target: space, coords: { clientX: 80, clientY: 12 } },
        ]);
        expect(close).not.toHaveBeenCalled();
    });

    it('a text selection that starts in the panel and ends outside keeps it open', async () => {
        const user = userEvent.setup();
        render(<Page />);
        const inside = screen.getByText('Panel text');
        const outside = screen.getByText('Empty board space');
        await user.pointer([{ keys: '[MouseLeft>]', target: inside }, { target: outside }, { keys: '[/MouseLeft]', target: outside }]);
        expect(close).not.toHaveBeenCalled();
    });

    it('a click outside the main area, such as on a toast or a portal, keeps it open', async () => {
        const user = userEvent.setup();
        render(<Page />);
        await user.click(screen.getByText('Toast outside main'));
        expect(close).not.toHaveBeenCalled();
    });

    it('a click while a popover is open only closes the popover', async () => {
        const user = userEvent.setup();
        render(<Page />);
        await user.click(screen.getByRole('button', { name: 'Repos' }));
        await user.click(screen.getByText('Menu padding'));
        await user.click(screen.getByText('Empty board space'));
        expect(close).not.toHaveBeenCalled();
    });

    it('a right click keeps it open', async () => {
        const user = userEvent.setup();
        render(<Page />);
        await user.pointer({ keys: '[MouseRight]', target: screen.getByText('Empty board space') });
        expect(close).not.toHaveBeenCalled();
    });

    it('keeps the panel open while the focused reply box holds text, as Escape does', async () => {
        const user = userEvent.setup();
        render(<Page />);
        await user.type(screen.getByRole('textbox', { name: 'Reply' }), 'Draft');
        await user.click(screen.getByText('Empty board space'));
        expect(close).not.toHaveBeenCalled();

        await user.click(screen.getByRole('textbox', { name: 'Note' }));
        await user.click(screen.getByText('Empty board space'));
        expect(close).toHaveBeenCalledTimes(1);
    });

    it('does nothing while no panel is open', async () => {
        const user = userEvent.setup();
        render(<Page active={false} />);
        await user.click(screen.getByText('Empty board space'));
        expect(close).not.toHaveBeenCalled();
    });
});

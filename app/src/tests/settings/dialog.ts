/** jsdom has no modal dialogs, so the app-kit ConfirmDialog gets an open flag to toggle. */
export function stubDialog(): void {
    HTMLDialogElement.prototype.showModal = function showModal(this: HTMLDialogElement) {
        this.open = true;
    };
    HTMLDialogElement.prototype.close = function close(this: HTMLDialogElement) {
        this.open = false;
    };
}

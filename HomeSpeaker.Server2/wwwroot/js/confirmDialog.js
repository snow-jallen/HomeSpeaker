// Opens and closes the native <dialog> rendered by Components/UI/ConfirmDialog.razor.
// showModal() puts it in the browser top layer (above the glass panels); idleController closes any open
// dialog when the screen goes ambient, and the dialog's close event tells Blazor it was dismissed.
export function open(dialog) {
    if (!dialog) {
        return;
    }

    if (!dialog.open) {
        dialog.showModal();
    }

    const target = dialog.querySelector('[data-autofocus]');
    if (target) {
        target.focus();
        if (typeof target.select === 'function') {
            target.select();
        }
    }
}

export function close(dialog) {
    if (dialog && dialog.open) {
        dialog.close();
    }
}

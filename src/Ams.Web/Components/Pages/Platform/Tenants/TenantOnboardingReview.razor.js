export function show(dialog) {
    if (!dialog.isConnected || dialog.open) return;
    // Blazor owns Escape dismissal so an in-flight review cannot be interrupted.
    dialog.addEventListener("cancel", event => event.preventDefault());
    dialog.showModal();
}

export function close(dialog) {
    if (dialog.open) dialog.close();
}

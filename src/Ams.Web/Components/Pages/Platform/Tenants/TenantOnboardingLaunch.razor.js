const registeredDialogs = new WeakSet();

export function show(dialog) {
    if (!dialog.isConnected || dialog.open) return;
    if (!registeredDialogs.has(dialog)) {
        // Blazor handles Escape so an in-flight invitation cannot be interrupted.
        dialog.addEventListener("cancel", event => event.preventDefault());
        registeredDialogs.add(dialog);
    }
    dialog.showModal();
}

export function close(dialog) {
    if (dialog.open) dialog.close();
}

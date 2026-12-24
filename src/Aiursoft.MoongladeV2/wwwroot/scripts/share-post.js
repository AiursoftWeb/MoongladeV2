const dialog = document.querySelector('#share-dialog');
const url = dialog.querySelector('input[readonly]');
const image = dialog.querySelector('img');
const copy = dialog.querySelector('[data-copied]');
const label = copy.textContent;

document.querySelector('#share-post').addEventListener('click', async () => {
    // Share the public permalink without query parameters or comment anchors.
    url.value = location.origin + location.pathname;
    copy.textContent = label;
    dialog.showModal();
    if (image.hidden) {
        try {
            const { default: qrcode } = await import('../node_modules/qrcode-generator/dist/qrcode.mjs');
            const code = qrcode(0, 'M');
            code.addData(url.value);
            code.make();
            image.src = code.createDataURL(5);
            image.hidden = false;
        } catch {
            // The permalink is still selectable if QR generation fails.
            image.hidden = true;
        }
    }
});

copy.addEventListener('click', async () => {
    try {
        await navigator.clipboard.writeText(url.value);
        copy.textContent = copy.dataset.copied;
    } catch {
        url.select();
    }
});

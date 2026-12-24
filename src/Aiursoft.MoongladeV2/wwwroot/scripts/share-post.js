const dialog = document.querySelector('#share-dialog');
const url = dialog.querySelector('input[readonly]');
const copy = dialog.querySelector('[data-copied]');
const label = copy.textContent;

document.querySelector('#share-post').addEventListener('click', () => {
    copy.textContent = label;
    dialog.showModal();
});

copy.addEventListener('click', async () => {
    try {
        await navigator.clipboard.writeText(url.value);
        copy.textContent = copy.dataset.copied;
    } catch {
        url.select();
    }
});

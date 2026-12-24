const likeForm = document.getElementById('post-like');
likeForm.addEventListener('submit', async event => {
    event.preventDefault();
    const button = likeForm.querySelector('button');
    const error = likeForm.querySelector('[role=alert]');
    const body = new FormData(likeForm);
    body.set('liked', button.getAttribute('aria-pressed') !== 'true');
    button.disabled = true;
    error.hidden = true;
    try {
        const response = await fetch(likeForm.action, { method: 'POST', body });
        if (!response.ok) throw new Error();
        const result = await response.json();
        button.setAttribute('aria-pressed', result.liked);
        button.querySelector('span').textContent = result.count;
    } catch {
        error.hidden = false;
    } finally {
        button.disabled = false;
    }
});

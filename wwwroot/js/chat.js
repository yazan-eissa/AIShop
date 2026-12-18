// ======================================================================
// קובץ: wwwroot/js/chat.js
// ווידג'ט עוזר ה-AI בדפדפן. מדבר רק עם השרת שלנו (/Chat/Ask), אף פעם לא ישירות עם ה-AI.
// ======================================================================

// AI chat widget.
// Browser --(POST JSON, anti-forgery header)--> /Chat/Ask on OUR server. The browser never calls the AI API.
(function () {
    const panel = document.getElementById('chat-panel');
    const toggle = document.getElementById('chat-toggle');
    const form = document.getElementById('chat-form');
    const input = document.getElementById('chat-input');
    const sendBtn = document.getElementById('chat-send');
    const messages = document.getElementById('chat-messages');
    if (!panel || !form) return;

    const token = document.querySelector('meta[name="request-verification-token"]')?.content ?? '';
    // מעצב מספר כמחיר בדולרים.
    const money = v => '$' + Number(v).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

    // פתיחה/סגירה של חלון הצ'אט.
    toggle.addEventListener('click', () => { panel.classList.toggle('d-none'); input.focus(); });
    document.getElementById('chat-close').addEventListener('click', () => panel.classList.add('d-none'));
    // שיחה חדשה: מוחק את ההיסטוריה בשרת ואת ההודעות במסך.
    document.getElementById('chat-reset').addEventListener('click', async () => {
        await fetch('/Chat/Reset', { method: 'POST', headers: { 'RequestVerificationToken': token } });
        messages.querySelectorAll('.chat-msg:not(:first-child), .chat-products').forEach(m => m.remove());
    });

    // מוסיף בועת הודעה לצ'אט (textContent בלבד — טקסט ה-AI לא מוזרק כ-HTML).
    function addMessage(cls, text) {
        const div = document.createElement('div');
        div.className = 'chat-msg ' + cls;
        div.textContent = text;              // textContent: AI output is never injected as HTML
        messages.appendChild(div);
        messages.scrollTop = messages.scrollHeight;
        return div;
    }

    // Product cards are built from DATABASE values returned by our server.
    // מציג כרטיסי מוצר מהנתונים שהשרת החזיר מהמסד (שם, מחיר, מלאי, מפרט).
    function addProducts(products) {
        if (!products || products.length === 0) return;
        const wrap = document.createElement('div');
        wrap.className = 'chat-products';
        for (const p of products) {
            const card = document.createElement('a');
            card.className = 'chat-product';
            card.href = p.detailsUrl;

            const img = document.createElement('img');
            img.src = p.imageUrl || '/images/placeholder.svg';
            img.alt = '';
            card.appendChild(img);

            const body = document.createElement('div');
            const name = document.createElement('div');
            name.className = 'fw-semibold';
            name.textContent = p.name;
            body.appendChild(name);

            const price = document.createElement('div');
            if (p.originalPrice) {
                const old = document.createElement('s');
                old.className = 'text-muted me-1';
                old.textContent = money(p.originalPrice);
                price.appendChild(old);
            }
            const cur = document.createElement('span');
            cur.className = 'text-success fw-bold';
            cur.textContent = money(p.price);
            price.appendChild(cur);
            body.appendChild(price);

            const stock = document.createElement('div');
            stock.className = 'small ' + (p.stock > 0 ? 'text-muted' : 'text-danger');
            stock.textContent = p.stock > 0 ? `In stock: ${p.stock}` : 'Out of stock';
            body.appendChild(stock);

            if (p.specifications) {
                const specs = document.createElement('div');
                specs.className = 'small text-secondary chat-specs';
                specs.textContent = p.specifications.split('\n').slice(0, 4).join(' · ');
                body.appendChild(specs);
            }
            card.appendChild(body);
            wrap.appendChild(card);
        }
        messages.appendChild(wrap);
        messages.scrollTop = messages.scrollHeight;
    }

    // שליחת שאלה: POST JSON ל-/Chat/Ask עם טוקן anti-forgery, והצגת התשובה או השגיאה (400/503).
    form.addEventListener('submit', async e => {
        e.preventDefault();
        const text = input.value.trim();
        if (!text) return;
        addMessage('user', text);
        input.value = '';
        input.disabled = sendBtn.disabled = true;
        const typing = addMessage('bot typing', 'Thinking…');

        try {
            const res = await fetch('/Chat/Ask', {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    'Accept': 'application/json',
                    'RequestVerificationToken': token
                },
                body: JSON.stringify({ message: text })
            });
            let data = null;
            try { data = await res.json(); } catch { /* non-JSON error page */ }
            typing.remove();

            if (!res.ok) {
                addMessage('error', (data && data.error) || `The assistant could not answer (HTTP ${res.status}).`);
                return;
            }
            addMessage('bot', data.answer);
            addProducts(data.products);
        } catch (err) {
            typing.remove();
            addMessage('error', 'Network error: the assistant could not be reached. Shopping still works normally.');
        } finally {
            input.disabled = sendBtn.disabled = false;
            input.focus();
        }
    });
})();

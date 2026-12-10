namespace TheAuthFit.API.Services;

/// <summary>
/// The single canonical copy of the four static policy pages' text (Shipping, Returns, Privacy,
/// Terms) - word-for-word the same as the frontend's own canonical copy in
/// `policy-page.component.ts`'s POLICIES map. Two independent, hand-maintained copies of the
/// same legal/informational text previously existed here (this file didn't exist yet, and
/// ClaudeChatService.cs's SystemPrompt had its own separately-typed condensed paraphrase) with no
/// shared source and a standing comment warning that editing one without the other would leave
/// the support chatbot quoting stale wording. This class is now the one place the *backend*
/// reads policy text from - both ClaudeChatService (for the support chatbot's system prompt) and
/// BotController (for the crawler-facing /shipping-policy etc pages) build their output from it.
///
/// The frontend's policy-page.component.ts still keeps its own copy for the real rendered page -
/// that one remains the real source of truth for what a human visitor sees, since it's richer
/// (actual HTML structure, Angular template bindings) than this plain-text model can represent.
/// IMPORTANT: if you ever edit the policy text in policy-page.component.ts, update this file to
/// match - there is still exactly one place on each side (frontend / backend) to keep in sync,
/// down from three.
/// </summary>
public static class PolicyContent
{
    public record Section(string Heading, string[] Body);
    public record Policy(string Slug, string Title, string Updated, Section[] Sections);

    public static readonly Policy Shipping = new(
        "shipping-policy", "Shipping Policy", "Last updated: December 2026",
        new[]
        {
            new Section("Processing time", new[]
            {
                "Orders are packed and handed to our courier partner within 1-2 business days of payment being confirmed. You'll get an SMS the moment your order is packed, and another once it ships with the courier name and tracking number."
            }),
            new Section("Delivery time", new[]
            {
                "Most orders arrive within 3-7 business days depending on your location. Metro cities are usually on the faster end of that range; remote pin codes can take a little longer.",
                "You can track your order at any time from My Account > Order history, or directly on the courier's site using the tracking number we send you."
            }),
            new Section("Shipping charges", new[]
            {
                "We offer free shipping on orders above the threshold shown at checkout. Below that, a flat shipping fee is added and shown clearly before you pay - there are no hidden charges."
            }),
            new Section("Serviceability", new[]
            {
                "We ship across India to every pin code our courier partners service. If your pin code isn't serviceable, you'll see a message at checkout before you complete payment."
            })
        });

    public static readonly Policy Returns = new(
        "returns-policy", "Returns & Refunds Policy", "Last updated: December 2026",
        new[]
        {
            new Section("Return window", new[]
            {
                "You can request a return within 7 days of delivery for any item that is faulty, wrong, or not as described, or simply doesn't work out for you. Items must be unworn, unwashed, with original tags and packaging intact."
            }),
            new Section("How to request a return", new[]
            {
                "Go to My Account > Request a return, pick the order and item, choose a reason (faulty, wrong item, wrong size, not as described, changed mind, or other), and submit. We'll review it and get back to you with pickup or drop-off instructions."
            }),
            new Section("Refunds", new[]
            {
                "Once we receive and inspect the returned item, refunds are processed to your original payment method, typically within 5-7 working days. If your order was cancelled before shipping, the refund follows the same timeline.",
                "A GST tax invoice for every order is available as a PDF download from Order history, which you may need for any refund or exchange correspondence."
            }),
            new Section("Non-returnable items", new[]
            {
                "Items marked as final sale, and any item showing signs of wear or missing its original tags, cannot be accepted for return."
            })
        });

    public static readonly Policy Privacy = new(
        "privacy-policy", "Privacy Policy", "Last updated: December 2026",
        new[]
        {
            new Section("What we collect", new[]
            {
                "To process your orders we collect your name, phone number, email (optional), delivery addresses, and order history. Your phone number is also used to send SMS updates about OTP sign-in, order confirmations, shipping, and delivery."
            }),
            new Section("How we use it", new[]
            {
                "Your information is used solely to fulfil orders, provide customer support, process returns and refunds, and - where you've opted in - send you offers such as our first-order discount. We do not sell your personal information to third parties."
            }),
            new Section("Payments", new[]
            {
                "Payments are processed securely by Razorpay. We never see or store your full card, UPI, or net-banking credentials - those are handled entirely within Razorpay's secure checkout."
            }),
            new Section("Refer & Earn bank details", new[]
            {
                "If you add a payout bank account under Refer & Earn, we collect the account holder name, account number, and IFSC code so we can pay out your referral commission by bank transfer. Your account number is encrypted before it's stored and is only ever decrypted to process a payout - it is never sold, shared with third parties, or used for any purpose other than paying you.",
                "You can update your saved bank details at any time from My Account > Refer & Earn, or request they be removed by contacting support."
            }),
            new Section("Your choices", new[]
            {
                "You can view and update your saved addresses and profile details any time from My Account, and you can request account deletion by contacting support."
            })
        });

    public static readonly Policy Terms = new(
        "terms", "Terms & Conditions", "Last updated: December 2026",
        new[]
        {
            new Section("Using this site", new[]
            {
                "By placing an order with The Auth Fit, you confirm the details you provide (name, phone, address) are accurate and that you're authorised to use the payment method selected at checkout."
            }),
            new Section("Pricing & availability", new[]
            {
                "Prices shown are inclusive of applicable GST unless stated otherwise, and are subject to change without notice. We reserve the right to cancel an order (with a full refund) if an item turns out to be unavailable or mispriced after you've ordered it."
            }),
            new Section("Coupons & offers", new[]
            {
                "Promotional codes and referral discounts are subject to the specific terms shown at the time they're applied (minimum order value, validity window, per-user usage limits) and cannot be combined unless explicitly stated."
            }),
            new Section("Contact", new[]
            {
                "For any questions about these terms, our shipping, returns, or privacy policy, please reach out through the contact details on our site."
            })
        });

    public static readonly Policy[] All = { Shipping, Returns, Privacy, Terms };
}

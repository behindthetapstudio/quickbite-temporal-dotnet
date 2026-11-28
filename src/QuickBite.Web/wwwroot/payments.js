// The only JavaScript in the project: Razorpay Checkout must run in the browser.
// Blazor calls quickbitePay.open(...) via JS interop; results go back to C# via the DotNetObjectReference.
window.quickbitePay = {
    open: function (opts, dotnetRef) {
        const rzp = new Razorpay({
            key: opts.keyId,                 // public key id (rzp_test_...)
            amount: opts.amountPaise,        // must match the Razorpay order
            currency: "INR",
            order_id: opts.gatewayOrderId,   // order_xxx created by the workflow's activity
            name: "QuickBite",
            description: opts.description,
            prefill: { name: opts.customerName, contact: opts.phone },
            notes: { quickbite_order_id: opts.orderId },
            theme: { color: "#e8541e" },
            handler: function (r) {
                dotnetRef.invokeMethodAsync("OnPaid", r.razorpay_payment_id, r.razorpay_order_id, r.razorpay_signature);
            },
            modal: {
                ondismiss: function () { dotnetRef.invokeMethodAsync("OnDismissed"); }
            }
        });
        rzp.on("payment.failed", function (r) {
            dotnetRef.invokeMethodAsync("OnFailed", r.error && r.error.description ? r.error.description : "Payment failed");
        });
        rzp.open();
    }
};

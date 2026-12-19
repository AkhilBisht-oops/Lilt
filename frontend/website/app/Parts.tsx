import { faq, plans, features } from "./content";
export function Questions() {
  return (
    <div>
      {faq.map(([q, a]) => (
        <details key={q} className="question">
          <summary>{q}</summary>
          <p>{a}</p>
        </details>
      ))}
    </div>
  );
}
export function Plans() {
  return (
    <div>
      <p className="sub">
        Proposed monthly prices in India. No plan is available for purchase.
      </p>
      <div className="plans">
        {plans.map((p) => (
          <div key={p.name}>
            <h3>{p.name}</h3>
            <strong>₹{p.amount}</strong>
            <p>{p.text}</p>
          </div>
        ))}
      </div>
    </div>
  );
}
export function Features() {
  return (
    <div className="features">
      {features.map(([n, title, txt]) => (
        <article key={n}>
          <span className="kicker">{n}</span>
          <h3>{title}</h3>
          <p>{txt}</p>
        </article>
      ))}
    </div>
  );
}

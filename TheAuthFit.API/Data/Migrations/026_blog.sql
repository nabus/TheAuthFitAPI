-- Blog / lookbook CMS: an admin-editable editorial post, shared by both "BLOG" articles and
-- "LOOKBOOK" photo features (same model, different Category).
CREATE TABLE IF NOT EXISTS blog_posts (
    id UUID PRIMARY KEY,
    title VARCHAR(255) NOT NULL,
    slug VARCHAR(255) NOT NULL UNIQUE,
    excerpt VARCHAR(500),
    body TEXT NOT NULL,
    cover_image_url VARCHAR(500),
    category VARCHAR(20) NOT NULL DEFAULT 'BLOG',
    status VARCHAR(20) NOT NULL DEFAULT 'DRAFT',
    author_name VARCHAR(100),
    tags VARCHAR(255),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    published_at TIMESTAMPTZ NULL
);
CREATE INDEX IF NOT EXISTS ix_blog_posts_slug ON blog_posts(slug);
CREATE INDEX IF NOT EXISTS ix_blog_posts_status_published ON blog_posts(status, published_at);
